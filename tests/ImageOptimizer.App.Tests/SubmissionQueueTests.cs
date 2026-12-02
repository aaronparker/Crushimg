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
        model.Submit([second]);
        model.SaveMetadataPolicy(false);

        Assert.HasCount(2, model.Submissions);
        Assert.HasCount(1, optimizer.Calls);
        Assert.AreEqual(MetadataPolicy.Preserve, optimizer.Calls[0].Policy);
        model.ClearCompleted();
        Assert.HasCount(2, model.Submissions);

        optimizer.Complete();
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(MetadataPolicy.RemoveNonessential, optimizer.Calls[1].Policy);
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
    public void SettingsAreLoadedAndFailedSaveDoesNotChangeSubmissionPolicy()
    {
        MemorySettings settings = new() { Policy = MetadataPolicy.RemoveNonessential };
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.IsTrue(model.RemoveMetadata);
        settings.FailSave = true;
        Assert.ThrowsExactly<IOException>(() => model.SaveMetadataPolicy(false));
        Assert.IsTrue(model.RemoveMetadata);
    }

    private static string Text(string key) => key switch
    {
        "BytesFormat" => "{0} bytes",
        "SavingsFormat" => "{0} bytes ({1:F2}%)",
        "ProcessingFormat" => "Processing {0}",
        "ErrorFormat" => "Error: {0}",
        _ => key
    };

    private sealed class MemorySettings : ISettingsStore
    {
        public MetadataPolicy Policy { get; set; }
        public bool FailSave { get; set; }
        public MetadataPolicy Load() => Policy;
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
        public List<(string Path, MetadataPolicy Policy, CancellationToken Token)> Calls { get; } = [];
        public TaskCompletionSource SecondStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<OptimizationResult> OptimizeAsync(string path, MetadataPolicy metadataPolicy, CancellationToken cancellationToken)
        {
            Calls.Add((path, metadataPolicy, cancellationToken));
            TaskCompletionSource<OptimizationResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            completions.Enqueue(completion);
            if (Calls.Count == 2)
            {
                SecondStarted.SetResult();
            }
            return completion.Task;
        }

        public void Complete() => completions.Dequeue().SetResult(new(OptimizationStatus.Optimized, 100, 80, "Verified"));
        public void Fail(Exception exception) => completions.Dequeue().SetException(exception);
    }
}
