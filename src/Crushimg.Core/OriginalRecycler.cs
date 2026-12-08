using System.Security.Cryptography;
using System.Resources;
using System.Runtime.InteropServices;
using System.Diagnostics;

namespace ImageOptimizer.Core;

public sealed record FileFingerprint(uint VolumeSerialNumber, ulong FileIndex, long LastWriteTime, uint NumberOfLinks, string Sha256)
{
    internal static FileFingerprint Create(TransactionalFileCommit.FileIdentity identity, byte[] data) =>
        new(identity.VolumeSerialNumber, identity.FileIndex, identity.LastWriteTime, identity.NumberOfLinks,
            Convert.ToHexString(SHA256.HashData(data)));

    internal bool Matches(FileStream file)
    {
        TransactionalFileCommit.FileIdentity identity = TransactionalFileCommit.ReadIdentity(file.SafeFileHandle);
        return identity.VolumeSerialNumber == VolumeSerialNumber && identity.FileIndex == FileIndex &&
            identity.LastWriteTime == LastWriteTime && identity.NumberOfLinks == NumberOfLinks &&
            Convert.ToHexString(SHA256.HashData(file)) == Sha256;
    }
}

public sealed record RecycleEvidence(FileFingerprint Original, FileFingerprint Output);

public interface IOriginalRecycler
{
    Task RecycleAsync(string original, string output, RecycleEvidence evidence);
}

public sealed class OriginalRecycler : IOriginalRecycler
{
    private static readonly ResourceManager Messages = new("ImageOptimizer.Core.Messages", typeof(OriginalRecycler).Assembly);
    private readonly Action<string> recycle;

    public OriginalRecycler() : this(RecycleWithShell)
    {
    }

    internal OriginalRecycler(Action<string> recycle)
    {
        this.recycle = recycle;
    }

    public Task RecycleAsync(string original, string output, RecycleEvidence evidence)
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                if (string.Equals(original, output, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(Messages.GetString("RecycleSamePath"));
                }

                using FileStream optimized = new(output, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!evidence.Output.Matches(optimized))
                {
                    throw new IOException(Messages.GetString("RecycleOutputChanged"));
                }

                using (FileStream source = new(original, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!evidence.Original.Matches(source))
                    {
                        throw new IOException(Messages.GetString("RecycleOriginalChanged"));
                    }
                }

                recycle(original);
                completion.SetResult();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static void RecycleWithShell(string path)
    {
        Guid iid = typeof(IShellItem).GUID;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, ref iid, out IShellItem item));
        IFileOperation? operation = null;
        try
        {
            operation = (IFileOperation)new FileOperation();
            const uint recycleOnDelete = 0x00080000;
            const uint warnIfPermanent = 0x00004000;
            const uint noConnectedElements = 0x00002000;
            const uint noRecursion = 0x00001000;
            Marshal.ThrowExceptionForHR(operation.SetOperationFlags(
                recycleOnDelete | warnIfPermanent | noConnectedElements | noRecursion));
            using Process process = Process.GetCurrentProcess();
            if (process.MainWindowHandle != 0)
            {
                Marshal.ThrowExceptionForHR(operation.SetOwnerWindow(process.MainWindowHandle));
            }
            Marshal.ThrowExceptionForHR(operation.DeleteItem(item, 0));
            Marshal.ThrowExceptionForHR(operation.PerformOperations());
            Marshal.ThrowExceptionForHR(operation.GetAnyOperationsAborted(out bool aborted));
            if (aborted)
            {
                throw new OperationCanceledException(Messages.GetString("RecycleCancelled"));
            }
        }
        finally
        {
            if (operation is not null)
            {
                Marshal.FinalReleaseComObject(operation);
            }
            Marshal.FinalReleaseComObject(item);
        }
    }

    [ComImport, Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
    private class FileOperation;

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem;

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(nint sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage(nint message);
        [PreserveSig] int SetProgressDialog(nint dialog);
        [PreserveSig] int SetProperties(nint properties);
        [PreserveSig] int SetOwnerWindow(nint window);
        [PreserveSig] int ApplyPropertiesToItem(nint item);
        [PreserveSig] int ApplyPropertiesToItems(nint items);
        [PreserveSig] int RenameItem(nint item, nint name, nint sink);
        [PreserveSig] int RenameItems(nint items, nint name);
        [PreserveSig] int MoveItem(nint item, nint destination, nint name, nint sink);
        [PreserveSig] int MoveItems(nint items, nint destination);
        [PreserveSig] int CopyItem(nint item, nint destination, nint name, nint sink);
        [PreserveSig] int CopyItems(nint items, nint destination);
        [PreserveSig] int DeleteItem(IShellItem item, nint sink);
        [PreserveSig] int DeleteItems(nint items);
        [PreserveSig] int NewItem(nint destination, uint attributes, nint name, nint template, nint sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string path, nint bindContext, ref Guid interfaceId, out IShellItem item);
}
