using ImageOptimizer.Core;
using ImageOptimizer.Services;
using ImageOptimizer.ViewModels;

namespace ImageOptimizer.App.Tests;

[TestClass]
public sealed class SubmissionQueueTests
{
    [TestMethod]
    [DataRow("image.PNG", "png.png")]
    [DataRow("image.jpg", "jpeg.png")]
    [DataRow("image.JPEG", "jpeg.png")]
    [DataRow("image.WeBp", "image.png")]
    public void SubmissionsUseTheSuppliedFormatIcon(string path, string icon)
    {
        Submission submission = new(path, MetadataPolicy.Preserve, Text);
        Assert.AreEqual("ms-appx:///Assets/" + icon, submission.IconPath);
    }

    [TestMethod]
    public async Task SubmissionsCapturePolicyAndRejectDuplicatesUntilCleared()
    {
        ControlledOptimizer optimizer = new();
        MemorySettings settings = new();
        MainPageViewModel model = new(optimizer, settings, Text);
        string first = Path.GetFullPath("first.png");
        string second = Path.GetFullPath("second.webp");
        model.Submit([first, first.ToUpperInvariant()]);
        model.SaveMetadataPolicy(true);
        model.SaveOutputOptions(true, "{name}-small");
        model.SavePreset(OptimizationPreset.HighQuality);
        model.Submit([second]);
        model.SaveMetadataPolicy(false);
        model.SavePreset(OptimizationPreset.Lossless);
        model.SaveOutputOptions(false, OutputOptions.DefaultTemplate);

        Assert.HasCount(2, model.Submissions);
        Assert.HasCount(1, optimizer.Calls);
        Assert.AreEqual(MetadataPolicy.Preserve, optimizer.Calls[0].Policy);
        Assert.AreEqual(OptimizationPreset.Lossless, optimizer.Calls[0].Preset);
        model.ClearCompleted();
        Assert.HasCount(2, model.Submissions);

        optimizer.Complete();
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(MetadataPolicy.RemoveNonessential, optimizer.Calls[1].Policy);
        Assert.AreEqual(new OutputOptions(true, "{name}-small"), optimizer.Calls[1].Output);
        Assert.AreEqual(OptimizationPreset.HighQuality, optimizer.Calls[1].Preset);
        model.ClearCompleted();
        Assert.HasCount(1, model.Submissions);
        Assert.AreEqual(second, model.Submissions[0].Path);

        optimizer.Complete();
        await model.WhenIdleAsync();
        model.Submit([second]);
        Assert.HasCount(2, optimizer.Calls);
        model.ClearCompleted();
        model.Submit([first]);
        Assert.HasCount(3, optimizer.Calls);
        optimizer.Complete();
        await model.WhenIdleAsync();
        Assert.AreEqual("20 bytes (20.00%)", model.Submissions[0].Savings);
    }

    [TestMethod]
    public async Task ClosingCancelsQueuedWorkAndWaitsForActiveFileSafety()
    {
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text);
        model.Submit(["active.jpg", "queued.png"]);
        Task stopped = model.StopAsync();

        Assert.IsFalse(stopped.IsCompleted);
        Assert.IsFalse(model.IsAccepting);
        Assert.IsTrue(optimizer.Calls[0].Token.IsCancellationRequested);
        model.Submit(["not-accepted.png"]);
        Assert.HasCount(2, model.Submissions);

        optimizer.Complete();
        await stopped;
        Assert.HasCount(1, optimizer.Calls);
        Assert.IsTrue(model.Submissions.All(item => item.IsCompleted));
        Assert.AreEqual("Cancelled", model.Submissions[1].Status);
    }

    [TestMethod]
    public async Task FailedSubmissionIsVisibleAndDoesNotStopTheQueue()
    {
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text);
        model.Submit(["failure.png", "next.png"]);
        optimizer.Fail(new IOException("Disk unavailable"));
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        optimizer.Complete();
        await model.WhenIdleAsync();

        Assert.AreEqual("Failed", model.Submissions[0].Status);
        StringAssert.Contains(model.Error, "Disk unavailable");
        Assert.AreEqual("Optimized", model.Submissions[1].Status);
    }

    [TestMethod]
    public async Task RetryRequeuesCompletedFilesWithCurrentSettings()
    {
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text);
        string path = Path.GetFullPath("retry.png");
        model.Submit([path]);
        optimizer.Complete();
        await model.WhenIdleAsync();

        Submission submission = model.Submissions[0];
        Assert.IsTrue(model.CanRetry);
        model.SaveMetadataPolicy(true);
        model.SaveOutputOptions(true, "{name}-retry");
        model.SavePreset(OptimizationPreset.HighQuality);

        model.Retry();

        Assert.HasCount(2, optimizer.Calls);
        Assert.AreSame(submission, model.Submissions[0]);
        Assert.AreEqual(path, optimizer.Calls[1].Path);
        Assert.AreEqual(MetadataPolicy.RemoveNonessential, optimizer.Calls[1].Policy);
        Assert.AreEqual(new OutputOptions(true, "{name}-retry"), optimizer.Calls[1].Output);
        Assert.AreEqual(OptimizationPreset.HighQuality, optimizer.Calls[1].Preset);
        Assert.IsFalse(submission.IsCompleted);
        Assert.AreEqual("Processing", submission.Status);
        Assert.IsFalse(model.CanRetry);

        optimizer.Complete();
        await model.WhenIdleAsync();
        Assert.IsTrue(model.CanRetry);
    }

    [TestMethod]
    public void SettingsAreLoadedAndFailedSaveDoesNotChangeSubmissionPolicy()
    {
        MemorySettings settings = new() { Policy = MetadataPolicy.RemoveNonessential };
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.IsTrue(model.RemoveMetadata);
        settings.FailSave = true;
        Assert.ThrowsExactly<IOException>(() => model.SaveMetadataPolicy(false));
        Assert.IsTrue(model.RemoveMetadata);
    }

    [TestMethod]
    public void OutputSettingsLoadAndRejectInvalidOrFailedChanges()
    {
        MemorySettings settings = new() { Output = new(true, "{name}-small") };
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.IsTrue(model.SaveAsNewFile);
        Assert.AreEqual("{name}-small", model.FilenameTemplate);
        Assert.ThrowsExactly<ArgumentException>(() => model.SaveOutputOptions(true, "../{name}"));
        settings.FailSave = true;
        Assert.ThrowsExactly<IOException>(() => model.SaveOutputOptions(false, "{name}-other"));
        Assert.IsTrue(model.SaveAsNewFile);
        Assert.AreEqual("{name}-small", model.FilenameTemplate);
    }

    [TestMethod]
    public void LossyReplacementMustBeConfirmedInEitherOrder()
    {
        MemorySettings settings = new();
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.IsTrue(model.RequiresLossyConfirmation(OptimizationPreset.HighQuality, false));
        Assert.ThrowsExactly<InvalidOperationException>(() => model.SavePreset(OptimizationPreset.HighQuality));
        Assert.AreEqual(OptimizationPreset.Lossless, settings.Preset);
        model.SavePreset(OptimizationPreset.HighQuality, confirmed: true);
        Assert.AreEqual(OptimizationPreset.HighQuality, settings.Preset);
        model.SaveOutputOptions(true, OutputOptions.DefaultTemplate);
        Assert.ThrowsExactly<InvalidOperationException>(() => model.SaveOutputOptions(false, OutputOptions.DefaultTemplate));
        Assert.IsTrue(settings.Output.SaveAsNewFile);
        model.SaveOutputOptions(false, OutputOptions.DefaultTemplate, confirmed: true);
        Assert.IsFalse(settings.Output.SaveAsNewFile);
        model.SavePreset(OptimizationPreset.SmallerFiles);
        Assert.AreEqual(OptimizationPreset.SmallerFiles, settings.Preset);
        settings.FailSave = true;
        Assert.ThrowsExactly<IOException>(() => model.SavePreset(OptimizationPreset.HighQuality));
        Assert.AreEqual(OptimizationPreset.SmallerFiles, model.Preset);
    }

    [TestMethod]
    public void InvalidOutputSettingsCannotActivateSavedLossyReplacement()
    {
        MemorySettings settings = new() { Preset = OptimizationPreset.HighQuality, FailLoadOutput = true };
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.AreEqual(OptimizationPreset.Lossless, model.Preset);
        StringAssert.Contains(model.Error, "Cannot load output");
    }

    [TestMethod]
    public async Task RecycleActionOnlyProcessesSuccessfulNewFilesAfterQueueFinishes()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MemorySettings settings = new() { Output = new(true, OutputOptions.DefaultTemplate) };
        MainPageViewModel model = new(optimizer, settings, Text, recycler);
        string first = Path.GetFullPath("original.jpg");
        string second = Path.GetFullPath("not-smaller.png");
        model.Submit([first, second]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", first + ".new", Evidence()));
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(model.CanDeleteOriginals);
        optimizer.Complete(new(OptimizationStatus.NotSmaller, 100, 100, "Not smaller"));
        await model.WhenIdleAsync();

        Assert.IsTrue(model.CanDeleteOriginals);
        List<Submission> eligible = model.GetDeletableOriginals();
        Assert.HasCount(1, eligible);
        Assert.AreEqual(first, eligible[0].Path);
        Task deletion = model.DeleteOriginalsAsync(eligible);
        Assert.IsFalse(model.CanDeleteOriginals);
        model.ClearCompleted();
        model.Submit(["another.png"]);
        Assert.HasCount(2, model.Submissions);
        recycler.Complete();
        await deletion;
        Assert.IsTrue(eligible[0].OriginalRecycled);
        Assert.IsFalse(model.CanDeleteOriginals);
        CollectionAssert.AreEqual(new[] { first }, recycler.Paths);
    }

    [TestMethod]
    public async Task RecycleFailureIsReportedAndCanBeRetried()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text, recycler);
        string first = Path.GetFullPath("original.jpg");
        model.Submit([first]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", first + ".new", Evidence()));
        await model.WhenIdleAsync();
        Task deletion = model.DeleteOriginalsAsync(model.GetDeletableOriginals());
        recycler.Fail(new IOException("changed"));
        await deletion;
        Assert.IsFalse(model.Submissions[0].OriginalRecycled);
        StringAssert.Contains(model.Submissions[0].Detail, "changed");
        Assert.AreEqual("RecycleSomeFailed", model.Error);
        Assert.IsTrue(model.CanDeleteOriginals);
    }

    private static RecycleEvidence Evidence() => new(new(1, 1, 1, 1, "original"), new(1, 2, 1, 1, "output"));

    private static string Text(string key) => key switch
    {
        "BytesFormat" => "{0} bytes",
        "SavingsFormat" => "{0} bytes ({1:F2}%)",
        "ProcessingFormat" => "Processing {0}",
        "ErrorFormat" => "Error: {0}",
        "RecycleFailed" => "Could not recycle: {0}",
        "PresetResultFormat" => "{0}: {1}",
        _ => key
    };

    private sealed class MemorySettings : ISettingsStore
    {
        public MetadataPolicy Policy { get; set; }
        public bool FailSave { get; set; }
        public bool FailLoadOutput { get; set; }
        public OutputOptions Output { get; set; } = OutputOptions.Default;
        public OptimizationPreset Preset { get; set; }
        public OptimizationPreset LoadPreset() => Preset;
        public void SavePreset(OptimizationPreset preset)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            Preset = preset;
        }
        public MetadataPolicy Load() => Policy;
        public WindowPlacement? LoadWindowPlacement() => null;
        public void SaveWindowPlacement(WindowPlacement placement) { }
        public OutputOptions LoadOutputOptions() => FailLoadOutput ? throw new IOException("Cannot load output") : Output;
        public void SaveOutputOptions(OutputOptions options)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            Output = options;
        }
        public void Save(MetadataPolicy policy)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            Policy = policy;
        }
    }

    private sealed class ControlledOptimizer : IImageOptimizationService
    {
        private readonly Queue<TaskCompletionSource<OptimizationResult>> completions = new();
        public List<(string Path, MetadataPolicy Policy, CancellationToken Token, OutputOptions? Output, OptimizationPreset Preset)> Calls { get; } = [];
        public TaskCompletionSource SecondStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<OptimizationResult> OptimizeAsync(string path, MetadataPolicy metadataPolicy, CancellationToken cancellationToken, OutputOptions? outputOptions = null,
            OptimizationPreset preset = OptimizationPreset.Lossless)
        {
            Calls.Add((path, metadataPolicy, cancellationToken, outputOptions, preset));
            TaskCompletionSource<OptimizationResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            completions.Enqueue(completion);
            if (Calls.Count == 2)
            {
                SecondStarted.SetResult();
            }
            return completion.Task;
        }

        public void Complete(OptimizationResult? result = null) =>
            completions.Dequeue().SetResult(result ?? new(OptimizationStatus.Optimized, 100, 80, "Verified"));
        public void Fail(Exception exception) => completions.Dequeue().SetException(exception);
    }

    private sealed class ControlledRecycler : IOriginalRecycler
    {
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Paths { get; } = [];
        public Task RecycleAsync(string original, string output, RecycleEvidence evidence)
        {
            Paths.Add(original);
            return completion.Task;
        }
        public void Complete() => completion.SetResult();
        public void Fail(Exception exception) => completion.SetException(exception);
    }
}
