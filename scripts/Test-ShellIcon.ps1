param(
    [Parameter(Mandatory)][string]$ExtensionPath
)

$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;

public static class ShellIconTest
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetClassObject(ref Guid clsid, ref Guid iid, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateInstance(IntPtr self, IntPtr outer, ref Guid iid, out IntPtr command);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIcon(IntPtr self, IntPtr items, out IntPtr icon);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint Release(IntPtr self);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr module);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    private static T Slot<T>(IntPtr instance, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), index * IntPtr.Size));

    public static void Check(string path)
    {
        IntPtr module = LoadLibrary(path);
        if (module == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        IntPtr factory = IntPtr.Zero, command = IntPtr.Zero, icon = IntPtr.Zero;
        try
        {
            IntPtr export = GetProcAddress(module, "DllGetClassObject");
            if (export == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            Guid clsid = new Guid("952CB21F-1289-43F8-8CAB-997DD5A2E718");
            Guid factoryId = new Guid("00000001-0000-0000-C000-000000000046");
            int hr = Marshal.GetDelegateForFunctionPointer<GetClassObject>(export)(ref clsid, ref factoryId, out factory);
            Marshal.ThrowExceptionForHR(hr);
            Guid commandId = new Guid("A08CE4D0-FA25-44AB-B57C-C7B1C323E0B9");
            hr = Slot<CreateInstance>(factory, 3)(factory, IntPtr.Zero, ref commandId, out command);
            Marshal.ThrowExceptionForHR(hr);
            hr = Slot<GetIcon>(command, 4)(command, IntPtr.Zero, out icon);
            if (hr != 0 || icon == IntPtr.Zero)
                throw new InvalidOperationException($"GetIcon did not return an icon (HRESULT 0x{hr:X8}).");
            string value = Marshal.PtrToStringUni(icon);
            int comma = value.LastIndexOf(',');
            if (comma < 1 || !int.TryParse(value.Substring(comma + 1), out int index))
                throw new InvalidOperationException("GetIcon returned an invalid icon resource string: " + value);
            string file = value.Substring(0, comma);
            if (!Path.IsPathFullyQualified(file) || !File.Exists(file))
                throw new InvalidOperationException("Icon resource path is not an existing absolute file: " + file);
            uint count = ExtractIconEx(file, index, out IntPtr large, out IntPtr small, 1);
            if (large != IntPtr.Zero) DestroyIcon(large);
            if (small != IntPtr.Zero) DestroyIcon(small);
            if (count == 0 || count == uint.MaxValue || large == IntPtr.Zero || small == IntPtr.Zero)
                throw new InvalidOperationException($"Windows could not extract both icon sizes from {value} (count {count}, large {large}, small {small}).");
            Console.WriteLine("Explorer command icon loads: " + value);
        }
        finally
        {
            if (icon != IntPtr.Zero) Marshal.FreeCoTaskMem(icon);
            if (command != IntPtr.Zero) Slot<Release>(command, 2)(command);
            if (factory != IntPtr.Zero) Slot<Release>(factory, 2)(factory);
            FreeLibrary(module);
        }
    }
}
'@
[ShellIconTest]::Check([IO.Path]::GetFullPath($ExtensionPath))
