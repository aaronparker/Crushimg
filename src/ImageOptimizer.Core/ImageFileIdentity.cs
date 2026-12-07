using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ImageOptimizer.Core;

public readonly record struct ImageFileIdentity(uint VolumeSerialNumber, ulong FileIndex)
{
    public static ImageFileIdentity Read(string path)
    {
        using SafeFileHandle handle = CreateFileW(path, 0x80, 7, 0, 3, 0, 0);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        TransactionalFileCommit.FileIdentity identity = TransactionalFileCommit.ReadIdentity(handle);
        return new(identity.VolumeSerialNumber, identity.FileIndex);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share,
        nint security, uint creation, uint flags, nint template);
}
