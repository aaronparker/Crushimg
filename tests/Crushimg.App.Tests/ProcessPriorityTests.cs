using ImageOptimizer.Core;
using ImageOptimizer.Services;
using ImageOptimizer.ViewModels;

namespace ImageOptimizer.App.Tests;

[TestClass]
public sealed class ProcessPriorityTests
{
    [TestMethod]
    public void StartupWithoutPolicyUsesPreferredNormalDefault()
    {
        MemorySettings settings = new();
        FakePriorityService priority = new(new ProcessPriorityPolicy(ProcessPriorityPolicyKind.Unmanaged));
        MainPageViewModel model = new(new StubOptimizer(), settings, key => key, priorityService: priority);

        Assert.AreEqual(ProcessPriority.Normal, model.PreferredPriority);
        Assert.AreEqual(ProcessPriority.Normal, model.SelectedPriority);
        Assert.IsFalse(model.PriorityManaged);
        Assert.AreEqual(ProcessPriority.Normal, model.EffectivePriority);
    }

    [TestMethod]
    public void ValidPolicyEnforcesWithoutSavingPreference()
    {
        MemorySettings settings = new() { Priority = ProcessPriority.Low };
        FakePriorityService priority = new(new ProcessPriorityPolicy(
            ProcessPriorityPolicyKind.EnforcedNormal, ProcessPriority.Normal));
        MainPageViewModel model = new(new StubOptimizer(), settings, key => key, priorityService: priority);

        model.SaveProcessPriority(ProcessPriority.Low);

        Assert.AreEqual(ProcessPriority.Low, model.PreferredPriority);
        Assert.AreEqual(ProcessPriority.Normal, model.SelectedPriority);
        Assert.AreEqual(ProcessPriority.Low, settings.Priority);
        Assert.IsTrue(model.PriorityManaged);
        Assert.AreEqual("ProcessPriorityManaged", model.PriorityStatus);
        Assert.AreEqual(0, settings.PrioritySaveCount);
    }

    [TestMethod]
    public void ReadFailureLeavesUserInControlAndDoesNotRetainOldEnforcement()
    {
        MemorySettings settings = new() { Priority = ProcessPriority.Low };
        FakePriorityService priority = new(new ProcessPriorityPolicy(ProcessPriorityPolicyKind.ReadFailure));
        MainPageViewModel model = new(new StubOptimizer(), settings, key => key, priorityService: priority);

        Assert.IsFalse(model.PriorityManaged);
        Assert.AreEqual(ProcessPriority.Low, model.SelectedPriority);
        Assert.AreEqual("ProcessPriorityReadWarning", model.PriorityWarning);
    }

    [TestMethod]
    public void ApplicationFailureReportsActualEffectivePriority()
    {
        FakePriorityService priority = new(
            new ProcessPriorityPolicy(ProcessPriorityPolicyKind.Unmanaged),
            new ProcessPriorityApplicationResult(ProcessPriority.Normal, new IOException("Denied")));
        MainPageViewModel model = new(new StubOptimizer(), new MemorySettings(), key =>
            key == "ProcessPriorityApplicationWarning" ? "Effective priority: {0}" : key,
            priorityService: priority);

        Assert.AreEqual(ProcessPriority.Normal, model.EffectivePriority);
        Assert.AreEqual("Effective priority: EffectivePriorityNormal", model.PriorityWarning);
    }

    private sealed class MemorySettings : ISettingsStore
    {
        public ProcessPriority Priority { get; set; } = ProcessPriority.Normal;
        public int PrioritySaveCount { get; private set; }

        public AppTheme LoadAppTheme() => AppTheme.System;
        public void SaveAppTheme(AppTheme theme) { }
        public MetadataOptions LoadMetadataOptions() => MetadataOptions.Default;
        public void SaveMetadataOptions(MetadataOptions options) { }
        public OptimizationPreset LoadPreset() => OptimizationPreset.Lossless;
        public void SavePreset(OptimizationPreset preset) { }
        public OutputOptions LoadOutputOptions() => OutputOptions.Default;
        public void SaveOutputOptions(OutputOptions options) { }
        public WindowPlacement? LoadWindowPlacement() => null;
        public void SaveWindowPlacement(WindowPlacement placement) { }
        public ProcessPriority LoadProcessPriority() => Priority;
        public void SaveProcessPriority(ProcessPriority priority)
        {
            Priority = priority;
            PrioritySaveCount++;
        }
    }

    private sealed class FakePriorityService(
        ProcessPriorityPolicy policy,
        ProcessPriorityApplicationResult? applicationResult = null) : IProcessPriorityService
    {
        private ProcessPriorityPolicy policy = policy;

        public ProcessPriorityPolicy ReadPolicy() => policy;

        public ProcessPriorityApplicationResult ApplyAndRead(ProcessPriority priority)
        {
            return applicationResult ?? new ProcessPriorityApplicationResult(priority);
        }
    }

    private sealed class StubOptimizer : IImageOptimizationService
    {
        public Task<OptimizationResult> OptimizeAsync(
            string path,
            MetadataPolicy metadataPolicy,
            CancellationToken cancellationToken,
            OutputOptions? outputOptions = null,
            OptimizationPreset preset = OptimizationPreset.Lossless)
        {
            return Task.FromResult(new OptimizationResult(OptimizationStatus.NotSmaller, 0, 0, ""));
        }
    }
}
