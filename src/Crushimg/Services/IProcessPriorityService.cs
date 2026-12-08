namespace ImageOptimizer.Services;

public enum ProcessPriorityPolicyKind
{
    Unmanaged,
    EnforcedNormal,
    EnforcedLow,
    Invalid,
    ReadFailure
}

public sealed record ProcessPriorityPolicy(ProcessPriorityPolicyKind Kind, ProcessPriority? EnforcedPriority = null);

public sealed record ProcessPriorityApplicationResult(ProcessPriority EffectivePriority, Exception? Failure = null);

public interface IProcessPriorityService
{
    ProcessPriorityPolicy ReadPolicy();
    ProcessPriorityApplicationResult ApplyAndRead(ProcessPriority priority);
}
