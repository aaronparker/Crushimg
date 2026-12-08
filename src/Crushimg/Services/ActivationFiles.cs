using System.Runtime.InteropServices;

namespace ImageOptimizer.Services;

public static class ActivationFiles
{
    public static IEnumerable<string> FromLaunchArguments(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return [];
        }

        nint argv = CommandLineToArgvW("ImageOptimizer " + arguments, out int count);
        if (argv == 0)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            List<string> paths = [];
            for (int index = 1; index < count; index++)
            {
                string path = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, index * nint.Size))!;
                if (!string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(path);
                }
            }
            return paths;
        }
        finally
        {
            _ = LocalFree(argv);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
