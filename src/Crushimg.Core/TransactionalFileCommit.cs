using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Resources;
using Microsoft.Win32.SafeHandles;

namespace ImageOptimizer.Core;

internal static class TransactionalFileCommit
{
    private static readonly ResourceManager Messages = new("ImageOptimizer.Core.CommitResources", typeof(TransactionalFileCommit).Assembly);
    // A rename cannot replace a file while its handle denies deletion. A transacted write
    // instead holds that protection through commit and rolls back incomplete writes.
    internal static void Commit(
        string path,
        byte[] expectedHash,
        string candidatePath,
        CancellationToken cancellationToken,
        FileIdentity? expectedIdentity = null,
        Action? beforeCommit = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SafeTransactionHandle transaction = CreateTransaction(0, 0, 0, 0, 0, 0, null);
        if (transaction.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        using SafeFileHandle handle = CreateFileTransactedW(
            path, 0x80000000 | 0x40000000, 1, 0, 3, 0x00200000, 0, transaction, 0, 0);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        FileIdentity identity = ReadIdentity(handle);

        if (identity.NumberOfLinks != 1 ||
            (identity.Attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly | FileAttributes.Encrypted)) != 0)
        {
            throw new IOException(Messages.GetString("UnsafeOriginal")!);
        }

        using FileStream original = new(handle, FileAccess.ReadWrite);
        if ((expectedIdentity is not null && identity != expectedIdentity) ||
            !SHA256.HashData(original).AsSpan().SequenceEqual(expectedHash))
        {
            throw new InputChangedException();
        }

        using FileStream candidate = new(
            candidatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (candidate.Length >= original.Length)
        {
            throw new IOException(Messages.GetString("NotSmaller")!);
        }

        cancellationToken.ThrowIfCancellationRequested();
        original.Position = 0;
        candidate.CopyTo(original);
        original.SetLength(candidate.Length);
        original.Flush(flushToDisk: true);
        beforeCommit?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        if (!CommitTransaction(transaction))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

    }

    internal static FileIdentity ReadIdentity(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out FileInformation information))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return new FileIdentity(
            information.VolumeSerialNumber,
            ((ulong)information.FileIndexHigh << 32) | information.FileIndexLow,
            ((long)information.LastWriteTime.dwHighDateTime << 32) | (uint)information.LastWriteTime.dwLowDateTime,
            information.NumberOfLinks,
            information.Attributes);
    }

    internal sealed record FileIdentity(
        uint VolumeSerialNumber, ulong FileIndex, long LastWriteTime, uint NumberOfLinks, FileAttributes Attributes);

    internal sealed class InputChangedException : IOException
    {
        internal InputChangedException() : base(Messages.GetString("ChangedExternally")!)
        {
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    private sealed class SafeTransactionHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private SafeTransactionHandle() : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("KtmW32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeTransactionHandle CreateTransaction(
        nint attributes, nint unitOfWork, uint options, uint isolationLevel,
        uint isolationFlags, uint timeout, string? description);

    [DllImport("KtmW32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CommitTransaction(SafeTransactionHandle transaction);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileTransactedW(
        string path, uint access, uint share, nint security, uint creation, uint flags,
        nint template, SafeTransactionHandle transaction, nint miniVersion, nint extended);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
