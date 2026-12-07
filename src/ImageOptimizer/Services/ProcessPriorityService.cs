using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace ImageOptimizer.Services;

public sealed class ProcessPriorityService : IProcessPriorityService
{
    private const string PolicyKeyPath = @"SOFTWARE\Policies\ImageTrim";
    private const string PolicyValueName = "ProcessPriority";
    private const uint NormalPriorityClass = 0x00000020;
    private const uint BelowNormalPriorityClass = 0x00004000;

    public ProcessPriorityPolicy ReadPolicy()
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? policyKey = baseKey.OpenSubKey(PolicyKeyPath, false);
            if (policyKey is null)
            {
                return new ProcessPriorityPolicy(ProcessPriorityPolicyKind.Unmanaged);
            }

            object? value = policyKey.GetValue(PolicyValueName, null, RegistryValueOptions.None);
            if (value is null)
            {
                return new ProcessPriorityPolicy(ProcessPriorityPolicyKind.Unmanaged);
            }

            if (policyKey.GetValueKind(PolicyValueName) != RegistryValueKind.DWord)
            {
                return new ProcessPriorityPolicy(ProcessPriorityPolicyKind.Invalid);
            }

            if (value is int integerValue)
            {
                return integerValue switch
                {
                    0 => new ProcessPriorityPolicy(ProcessPriorityPolicyKind.EnforcedNormal, ProcessPriority.Normal),
                    1 => new ProcessPriorityPolicy(ProcessPriorityPolicyKind.EnforcedLow, ProcessPriority.Low),
                    _ => new ProcessPriorityPolicy(ProcessPriorityPolicyKind.Invalid)
                };
            }

            return new ProcessPriorityPolicy(ProcessPriorityPolicyKind.Invalid);
        }
        catch (Exception exception)
        {
            TracePolicyFailure(exception);
            return new ProcessPriorityPolicy(ProcessPriorityPolicyKind.ReadFailure);
        }
    }

    public ProcessPriorityApplicationResult ApplyAndRead(ProcessPriority priority)
    {
        uint priorityClass = priority == ProcessPriority.Low ? BelowNormalPriorityClass : NormalPriorityClass;
        try
        {
            nint process = GetCurrentProcess();
            if (!SetPriorityClass(process, priorityClass))
            {
                int error = Marshal.GetLastPInvokeError();
                throw new Win32Exception(error);
            }

            uint effective = GetPriorityClass(process);
            if (effective == 0)
            {
                int error = Marshal.GetLastPInvokeError();
                throw new Win32Exception(error);
            }

            ProcessPriority effectivePriority = effective switch
            {
                BelowNormalPriorityClass => ProcessPriority.Low,
                NormalPriorityClass => ProcessPriority.Normal,
                _ => priority
            };
            if (effective != priorityClass)
            {
                throw new InvalidOperationException($"Windows reported priority class 0x{effective:X8} after applying 0x{priorityClass:X8}.");
            }

            return new ProcessPriorityApplicationResult(effectivePriority);
        }
        catch (Exception exception)
        {
            ProcessPriority effective = ReadEffectivePriority();
            return new ProcessPriorityApplicationResult(effective, exception);
        }
    }

    private static ProcessPriority ReadEffectivePriority()
    {
        nint process = GetCurrentProcess();
        uint effective = GetPriorityClass(process);
        return effective == BelowNormalPriorityClass ? ProcessPriority.Low : ProcessPriority.Normal;
    }

    private static void TracePolicyFailure(Exception exception)
    {
        System.Diagnostics.Trace.TraceError("Unable to read the ImageTrim process priority policy: " + exception);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(nint process, uint priorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetPriorityClass(nint process);
}
