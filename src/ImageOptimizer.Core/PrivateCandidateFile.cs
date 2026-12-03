using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ImageOptimizer.Core;

internal sealed class PrivateCandidateFile : IDisposable
{
    private readonly FileStream stream;
    private bool published;

    private PrivateCandidateFile(string path, FileStream stream)
    {
        Path = path;
        this.stream = stream;
    }

    internal string Path { get; }
    internal TransactionalFileCommit.FileIdentity Identity => TransactionalFileCommit.ReadIdentity(stream.SafeFileHandle);

    internal bool TryPublish(string destination)
    {
        byte[] name = Encoding.Unicode.GetBytes(destination);
        int rootOffset = IntPtr.Size == 8 ? 8 : 4;
        int lengthOffset = rootOffset + IntPtr.Size;
        int nameOffset = lengthOffset + sizeof(uint);
        byte[] information = new byte[nameOffset + name.Length];
        BitConverter.GetBytes(name.Length).CopyTo(information, lengthOffset);
        name.CopyTo(information, nameOffset);
        if (SetFileInformationByHandle(stream.SafeFileHandle, 3, information, (uint)information.Length))
        {
            published = true;
            return true;
        }

        int error = Marshal.GetLastWin32Error();
        if (error is 80 or 183)
        {
            return false;
        }

        throw new Win32Exception(error);
    }

    internal static PrivateCandidateFile Create(string directory, byte[] contents)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(
                "D:P(A;;FA;;;OW)(A;;FA;;;SY)", 1, out nint descriptor, out _))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            string path = System.IO.Path.Combine(directory, ".imageoptimizer-" + Guid.NewGuid().ToString("N") + ".tmp");
            SecurityAttributes attributes = new()
            {
                Length = (uint)Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor
            };
            SafeFileHandle handle = CreateFile(path, 0x80000000 | 0x40000000 | 0x10000, 1, ref attributes, 1, 0x80, 0);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }

            FileStream stream;
            try
            {
                stream = new FileStream(handle, FileAccess.ReadWrite);
            }
            catch
            {
                bool deleted = SetFileInformationByHandle(handle, 4, [1], 1);
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (!deleted)
                {
                    throw new Win32Exception(error, "Could not delete the temporary candidate: " + path);
                }

                throw;
            }

            PrivateCandidateFile candidate = new(path, stream);
            try
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
                return candidate;
            }
            catch
            {
                candidate.Dispose();
                throw;
            }
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    public void Dispose()
    {
        try
        {
            byte[] delete = [1];
            if (!published && !SetFileInformationByHandle(stream.SafeFileHandle, 4, delete, 1))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not delete the temporary candidate: " + Path);
            }
        }
        finally
        {
            stream.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public uint Length;
        public nint SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool InheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
        string descriptor, uint revision, out nint securityDescriptor, out uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint memory);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(
        string path, uint access, uint share, ref SecurityAttributes attributes,
        uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, byte[] information, uint size);
}
