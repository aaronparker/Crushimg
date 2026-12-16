using ImageOptimizer.Core;
using ImageOptimizer.Services;
using ImageOptimizer.ViewModels;

namespace ImageOptimizer.App.Tests;

[TestClass]
public sealed class SubmissionQueueTests
{
    [TestMethod]
    public async Task FailedSubmissionUsesBrokenIconAndRetryRestoresFileIcon()
    {
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text);
        model.Submit(["broken.png"]);
        Assert.AreEqual("ms-appx:///Assets/fileicons/png.png", model.Submissions[0].IconPath);

        optimizer.Complete(new(OptimizationStatus.Failed, 100, 100, "Unreadable"));
        await model.WhenIdleAsync();
        Assert.AreEqual("ms-appx:///Assets/fileicons/broken.png", model.Submissions[0].IconPath);

        model.Retry();
        Assert.AreEqual("ms-appx:///Assets/fileicons/png.png", model.Submissions[0].IconPath);
        optimizer.Complete(new(OptimizationStatus.Failed, 100, 100, "Unreadable"));
        await model.WhenIdleAsync();
        await model.StopAsync();
    }

    [TestMethod]
    public async Task RunStatisticsCountSuccessfulOperationsAcrossRetryAndClear()
    {
        ControlledOptimizer optimizer = new();
        MemorySettings settings = new() { Output = new(true, OutputOptions.DefaultTemplate) };
        MainPageViewModel model = new(optimizer, settings, Text);
        Assert.AreEqual(string.Format("Size reduction: {0:N2} MB | Average: —", 0), model.RunStatistics);

        model.Submit(["first.png"]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 1_000_000, 500_000, "Saved", "first-new.png"));
        await model.WhenIdleAsync();
        model.Retry();
        optimizer.Complete(new(OptimizationStatus.Optimized, 100_000_000, 90_000_000, "Saved", "second-new.png"));
        await model.WhenIdleAsync();
        Assert.AreEqual(string.Format("Size reduction: {0:N2} MB | Average: {1:N1}%", 10.5m, 30), model.RunStatistics);

        model.ClearCompleted();
        model.Submit(["unchanged.png"]);
        optimizer.Complete(new(OptimizationStatus.NotSmaller, 100, 100, "Not smaller"));
        await model.WhenIdleAsync();
        model.Submit(["failed.png"]);
        optimizer.Complete(new(OptimizationStatus.Failed, 100, 0, "Failed"));
        await model.WhenIdleAsync();
        Assert.AreEqual(string.Format("Size reduction: {0:N2} MB | Average: {1:N1}%", 10.5m, 30), model.RunStatistics);

        MainPageViewModel reopened = new(new ControlledOptimizer(), settings, Text);
        Assert.AreEqual(string.Format("Size reduction: {0:N2} MB | Average: —", 0), reopened.RunStatistics);
        await model.StopAsync();
        await reopened.StopAsync();
    }

    [TestMethod]
    public async Task RunStatisticsShowSmallPositiveReduction()
    {
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text);
        model.Submit(["small.png"]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 99, "Saved"));
        await model.WhenIdleAsync();
        Assert.AreEqual(string.Format("Size reduction: <{0:N2} MB | Average: {1:N1}%", 0.01m, 1), model.RunStatistics);
        await model.StopAsync();
    }

    [TestMethod]
    public async Task WatchNoticeDismissalPersistsAcrossViewModels()
    {
        MemorySettings settings = new();
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.IsTrue(model.IsWatchOutputNoticeOpen);
        model.DismissWatchOutputNotice();
        Assert.IsFalse(model.IsWatchOutputNoticeOpen);
        MainPageViewModel reopened = new(new ControlledOptimizer(), settings, Text);
        Assert.IsFalse(reopened.IsWatchOutputNoticeOpen);
        await model.StopAsync();
        await reopened.StopAsync();
    }

    [TestMethod]
    public async Task FailedWatchNoticeSaveKeepsTheNoticeOpen()
    {
        MemorySettings settings = new() { FailSave = true };
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.ThrowsExactly<IOException>(() => model.DismissWatchOutputNotice());
        Assert.IsTrue(model.IsWatchOutputNoticeOpen);
        Assert.IsFalse(settings.LoadWatchOutputNoticeDismissed());
        await model.StopAsync();
    }

    [TestMethod]
    public async Task MinimizeOnCloseRequiresAnEnabledFolderAndKeepsSavedPreferenceOnFailure()
    {
        MemorySettings settings = new();
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.IsFalse(model.ShouldMinimizeOnClose);
        model.SaveMinimizeOnClose(true);
        Assert.IsFalse(model.ShouldMinimizeOnClose);

        WatchedFolder folder = new(Path.GetFullPath("unavailable"), false, Text);
        model.WatchedFolders.Add(folder);
        Assert.IsFalse(model.ShouldMinimizeOnClose);
        folder.IsEnabled = true;
        folder.Status = "Unavailable";
        Assert.IsTrue(model.ShouldMinimizeOnClose);

        settings.FailSave = true;
        Assert.ThrowsExactly<IOException>(() => model.SaveMinimizeOnClose(false));
        Assert.IsTrue(model.ShouldMinimizeOnClose);
        settings.FailSave = false;
        model.SaveMinimizeOnClose(false);
        Assert.IsFalse(model.ShouldMinimizeOnClose);

        model.SaveMinimizeOnClose(true);
        MainPageViewModel reopened = new(new ControlledOptimizer(), settings, Text);
        Assert.IsTrue(reopened.MinimizeOnClose);
        await model.StopAsync();
        Assert.IsFalse(model.ShouldMinimizeOnClose);
        await reopened.StopAsync();
    }

    [TestMethod]
    public async Task QuickFolderAvailabilityTracksRestoredAddedAndRemovedFolders()
    {
        using FolderWatchService watches = new();
        MemorySettings settings = new();
        string downloads = FolderWatchService.NormalizePath(Path.GetTempPath());
        string screenshots = FolderWatchService.NormalizePath(Directory.GetCurrentDirectory());
        Assert.AreNotEqual(downloads, screenshots);
        settings.SaveWatchedFolders([new(screenshots, false)]);
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text, folderWatchService: watches);
        Assert.AreEqual("ms-appx:///Assets/fileicons/folder.png", model.WatchedFolders[0].IconPath);
        model.SetQuickWatchFolders(downloads + Path.DirectorySeparatorChar, screenshots.ToUpperInvariant());
        Assert.IsTrue(model.CanAddDownloadsFolder);
        Assert.IsFalse(model.CanAddScreenshotsFolder);
        Assert.AreEqual("ms-appx:///Assets/fileicons/screenshots.png", model.WatchedFolders[0].IconPath);

        List<string?> changes = [];
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        WatchedFolder added = (await model.AddWatchedFolderAsync(downloads))!;
        Assert.AreEqual("ms-appx:///Assets/fileicons/downloads.png", added.IconPath);
        Assert.IsFalse(model.CanAddDownloadsFolder);
        CollectionAssert.Contains(changes, nameof(model.CanAddDownloadsFolder));
        Assert.HasCount(2, settings.LoadWatchedFolders());
        Assert.AreSame(added, await model.AddWatchedFolderAsync(downloads.ToUpperInvariant()));
        Assert.HasCount(2, model.WatchedFolders);

        model.SetQuickWatchFolders(null, null);
        Assert.AreEqual("ms-appx:///Assets/fileicons/folder.png", model.WatchedFolders[0].IconPath);
        Assert.AreEqual("ms-appx:///Assets/fileicons/folder.png", added.IconPath);
        model.SetQuickWatchFolders(downloads, screenshots);
        model.RemoveWatchedFolder(model.WatchedFolders[0]);
        Assert.IsTrue(model.CanAddScreenshotsFolder);
        model.RemoveWatchedFolder(added);
        Assert.IsTrue(model.CanAddDownloadsFolder);
        Assert.IsEmpty(settings.LoadWatchedFolders());
        await model.StopAsync();
    }

    [TestMethod]
    public async Task AutomaticSubmissionsShareTheQueueAndCaptureSettingsBeforeProcessing()
    {
        using FolderWatchService watches = new();
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text, folderWatchService: watches);
        string folder = Path.GetFullPath("watched");
        model.WatchedFolders.Add(new(folder, true, Text));
        model.Submit(["manual.png"]);
        model.SaveMetadataOptions(false, true);
        model.SaveOutputOptions(true, "{name}-watch");
        model.SavePreset(OptimizationPreset.HighQuality);
        model.SaveRemoveAuxiliaryImages(true, confirmed: true);
        WatchArrival arrival = new(Path.Combine(folder, "auto.jpg"), folder, CancellationToken.None);
        model.SubmitWatchArrival(arrival);
        model.SaveRemoveAuxiliaryImages(false);
        model.SaveMetadataOptions(false, false);
        model.SavePreset(OptimizationPreset.Lossless);
        Assert.HasCount(1, optimizer.Calls);
        Assert.AreEqual(1, model.WatchedFolders[0].QueuedCount);
        optimizer.Complete();
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(arrival.Path, optimizer.Calls[1].Path);
        Assert.AreEqual(MetadataPolicy.RemoveNonessential, optimizer.Calls[1].Policy);
        Assert.AreEqual(new OutputOptions(true, "{name}-watch", RemoveAuxiliaryImages: true), optimizer.Calls[1].Output);
        Assert.AreEqual(OptimizationPreset.HighQuality, optimizer.Calls[1].Preset);
        Assert.AreEqual(1, model.WatchedFolders[0].ProcessingCount);
        Assert.AreEqual(0, model.WatchedFolders[0].ProcessedCount);
        optimizer.Complete();
        await model.WhenIdleAsync();
        Assert.AreEqual(0, model.WatchedFolders[0].ProcessingCount);
        Assert.AreEqual(1, model.WatchedFolders[0].ProcessedCount);
        Assert.AreEqual("Queued: 0 | Processing: 0 | Processed: 1", model.WatchedFolders[0].Activity);
        model.ClearCompleted();
        Assert.AreEqual(1, model.WatchedFolders[0].ProcessedCount);
        await model.StopAsync();
    }

    [TestMethod]
    public async Task DisablingDropsPendingAutomaticWorkButFinishesTheRunningImage()
    {
        using FolderWatchService watches = new();
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text, folderWatchService: watches);
        string folderPath = Path.GetFullPath("watched");
        WatchedFolder folder = new(folderPath, true, Text);
        model.WatchedFolders.Add(folder);
        WatchArrival active = new(Path.Combine(folderPath, "active.png"), folderPath, CancellationToken.None);
        WatchArrival pending = new(Path.Combine(folderPath, "pending.png"), folderPath, CancellationToken.None);
        model.SubmitWatchArrival(active);
        model.SubmitWatchArrival(pending);
        model.Submit(["manual-after.png"]);
        await model.SetWatchedFolderEnabledAsync(folder, false);
        Assert.IsFalse(optimizer.Calls[0].Token.IsCancellationRequested);
        Assert.AreEqual("Cancelled", model.Submissions[1].Status);
        Assert.AreEqual(0, folder.QueuedCount);
        optimizer.Complete();
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(Path.GetFullPath("manual-after.png"), optimizer.Calls[1].Path);
        optimizer.Complete();
        await model.WhenIdleAsync();
        Assert.HasCount(2, optimizer.Calls);
        Assert.AreEqual(1, folder.ProcessedCount);
        Assert.AreEqual("WatchDisabled", folder.EnabledLabel);
        await model.SetWatchedFolderEnabledAsync(folder, true);
        Assert.AreEqual("WatchWatching", folder.EnabledLabel);
        Assert.AreEqual(1, folder.ProcessedCount);
        await model.StopAsync();
    }

    [TestMethod]
    public async Task RemovingAFolderCancelsReadinessWithoutDeletingItsFiles()
    {
        using FolderWatchService watches = new();
        MainPageViewModel model = new(new ControlledOptimizer(), new MemorySettings(), Text, folderWatchService: watches);
        string path = Path.GetFullPath("watched");
        WatchedFolder folder = new(path, true, Text);
        model.WatchedFolders.Add(folder);
        TaskCompletionSource<bool> readiness = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WatchArrival arrival = new(Path.Combine(path, "waiting.jpg"), path, CancellationToken.None)
        {
            Readiness = readiness.Task
        };
        model.SubmitWatchArrival(arrival);
        model.RemoveWatchedFolder(folder);
        Assert.IsTrue(arrival.Token.IsCancellationRequested);
        Assert.HasCount(0, model.WatchedFolders);
        Assert.AreEqual("Cancelled", model.Submissions[0].Status);
        readiness.SetResult(false);
        await model.WhenIdleAsync();
        await model.StopAsync();
    }

    [TestMethod]
    public async Task AutomaticPathReuseDoesNotAllowDuplicateManualWorkWhenOldResultsAreCleared()
    {
        using FolderWatchService watches = new();
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text, folderWatchService: watches);
        string folder = Path.GetFullPath("watched");
        model.WatchedFolders.Add(new(folder, true, Text));
        string path = Path.Combine(folder, "reused.png");
        model.Submit([path]);
        optimizer.Complete();
        await model.WhenIdleAsync();
        model.SubmitWatchArrival(new(path, folder, CancellationToken.None));
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.HasCount(2, model.Submissions);
        model.ClearCompleted();
        model.Submit([path]);
        Assert.HasCount(1, model.Submissions);
        optimizer.Complete();
        await model.WhenIdleAsync();
        await model.StopAsync();
    }

    [TestMethod]
    public async Task AutomaticReadinessFailureIsVisibleAndDoesNotStopTheQueue()
    {
        using FolderWatchService watches = new();
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text, folderWatchService: watches);
        string folder = Path.GetFullPath("watched");
        model.WatchedFolders.Add(new(folder, true, Text));
        WatchArrival unreadable = new(Path.Combine(folder, "unreadable.png"), folder, CancellationToken.None)
        {
            Readiness = Task.FromResult(false)
        };
        model.SubmitWatchArrival(unreadable);
        model.Submit(["next.png"]);
        Assert.AreEqual("Failed", model.Submissions[0].Status);
        StringAssert.Contains(model.Submissions[0].Detail, "WatchReadinessTimeout");
        Assert.AreEqual(0, model.WatchedFolders[0].ProcessedCount);
        Assert.HasCount(1, optimizer.Calls);
        optimizer.Complete();
        await model.WhenIdleAsync();
        Assert.AreEqual("Optimized", model.Submissions[1].Status);
        await model.StopAsync();
    }

    [TestMethod]
    public async Task WatchProcessedCountIncludesFailedAttemptsButNotCancelledWork()
    {
        using FolderWatchService watches = new();
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text, folderWatchService: watches);
        string path = Path.GetFullPath("watched");
        WatchedFolder folder = new(path, true, Text);
        model.WatchedFolders.Add(folder);
        model.SubmitWatchArrival(new(Path.Combine(path, "failed.png"), path, CancellationToken.None));
        optimizer.Complete(new(OptimizationStatus.Failed, 100, 0, "Failed"));
        await model.WhenIdleAsync();
        Assert.AreEqual(1, folder.ProcessedCount);

        model.SubmitWatchArrival(new(Path.Combine(path, "cancelled.png"), path, CancellationToken.None));
        optimizer.Complete(new(OptimizationStatus.Cancelled, 0, 0, "Cancelled"));
        await model.WhenIdleAsync();
        Assert.AreEqual(1, folder.ProcessedCount);
        await model.StopAsync();
    }

    [TestMethod]
    public async Task ClearCompletedAvailabilityTracksProcessingRetryAndClearing()
    {
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text);
        List<bool> changes = [];
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.CanClearCompleted))
            {
                changes.Add(model.CanClearCompleted);
            }
        };

        Assert.IsFalse(model.CanClearCompleted);
        model.Submit(["first.png", "second.png"]);
        Assert.IsFalse(model.CanClearCompleted);
        optimizer.Complete();
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(model.CanClearCompleted);
        CollectionAssert.Contains(changes, true);

        model.ClearCompleted();
        Assert.IsFalse(model.CanClearCompleted);
        Assert.IsFalse(changes[^1]);
        optimizer.Complete();
        await model.WhenIdleAsync();
        Assert.IsTrue(model.CanClearCompleted);

        model.Retry();
        Assert.IsFalse(model.CanClearCompleted);
        Assert.IsFalse(changes[^1]);
        optimizer.Complete();
        await model.WhenIdleAsync();
        Assert.IsTrue(model.CanClearCompleted);
        model.ClearCompleted();
        Assert.IsFalse(model.CanClearCompleted);
        Assert.IsFalse(changes[^1]);
    }

    [TestMethod]
    [DataRow("image.PNG", "png.png")]
    [DataRow("animation.apng", "apng.png")]
    [DataRow("image.jpg", "jpeg.png")]
    [DataRow("image.JPEG", "jpeg.png")]
    [DataRow("photo.heic", "heic.png")]
    [DataRow("photo.dng", "dng.png")]
    [DataRow("camera.cr3", "raw.png")]
    [DataRow("archive.7z", "7z.png")]
    [DataRow("archive.zip", "zip.png")]
    [DataRow("image.WeBp", "image.png")]
    [DataRow("unknown.bin", "file.png")]
    public void SubmissionsUseTheSuppliedFormatIcon(string path, string icon)
    {
        Submission submission = new(path, MetadataPolicy.Preserve, Text);
        Assert.AreEqual("ms-appx:///Assets/fileicons/" + icon, submission.IconPath);
    }

    [TestMethod]
    public async Task SubmissionsCapturePolicyAndRejectDuplicatesUntilCleared()
    {
        ControlledOptimizer optimizer = new();
        MemorySettings settings = new();
        MainPageViewModel model = new(optimizer, settings, Text);
        string first = Path.GetFullPath("first.png");
        string second = Path.GetFullPath("second.jpeg");
        model.Submit([first, first.ToUpperInvariant()]);
        model.SaveMetadataOptions(false, true);
        model.SaveOutputOptions(true, "{name}-small");
        model.SavePreset(OptimizationPreset.HighQuality);
        model.Submit([second]);
        model.SaveMetadataOptions(false, false);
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
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task SubmissionsCaptureIndependentFormatSettings(bool png, bool jpeg)
    {
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text);
        model.SaveMetadataOptions(png, jpeg);
        model.Submit(["image.PNG", "image.APNG", "image.jpg", "image.JPEG", "image.MPO", "image.webp"]);
        model.SaveMetadataOptions(!png, !jpeg);

        CollectionAssert.AreEqual(
            new[]
            {
                png ? MetadataPolicy.RemoveNonessential : MetadataPolicy.Preserve,
                png ? MetadataPolicy.RemoveNonessential : MetadataPolicy.Preserve,
                jpeg ? MetadataPolicy.RemoveNonessential : MetadataPolicy.Preserve,
                jpeg ? MetadataPolicy.RemoveNonessential : MetadataPolicy.Preserve,
                jpeg ? MetadataPolicy.RemoveNonessential : MetadataPolicy.Preserve,
                MetadataPolicy.Preserve
            },
            model.Submissions.Select(item => item.MetadataPolicy).ToArray());

        Task stopped = model.StopAsync();
        optimizer.Complete();
        await stopped;
    }

    [TestMethod]
    public async Task RetryUsesCurrentSettingForEachFormat()
    {
        ControlledOptimizer optimizer = new();
        MainPageViewModel model = new(optimizer, new MemorySettings(), Text);
        model.SaveMetadataOptions(true, false);
        model.Submit(["retry.png", "retry.jpg"]);
        optimizer.Complete();
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        optimizer.Complete();
        await model.WhenIdleAsync();

        model.SaveMetadataOptions(false, true);
        model.Retry();
        Assert.AreEqual(MetadataPolicy.Preserve, model.Submissions[0].MetadataPolicy);
        Assert.AreEqual(MetadataPolicy.RemoveNonessential, model.Submissions[1].MetadataPolicy);
        Task stopped = model.StopAsync();
        optimizer.Complete();
        await stopped;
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
        model.SaveMetadataOptions(true, false);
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
        MemorySettings settings = new() { Metadata = new(true, false) };
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.IsTrue(model.RemovePngMetadata);
        Assert.IsFalse(model.RemoveJpegMetadata);
        settings.FailSave = true;
        Assert.ThrowsExactly<IOException>(() => model.SaveMetadataOptions(false, true));
        Assert.IsTrue(model.RemovePngMetadata);
        Assert.IsFalse(model.RemoveJpegMetadata);
    }

    [TestMethod]
    public void OutputSettingsLoadAndRejectInvalidOrFailedChanges()
    {
        MemorySettings settings = new() { Output = new(true, "{name}-small") };
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        Assert.IsTrue(model.SaveAsNewFile);
        Assert.AreEqual("{name}-small", model.FilenameTemplate);
        model.SaveAutomaticallyRecycleOriginals(true);
        model.SaveOutputOptions(true, "{name}-other");
        Assert.IsTrue(settings.Output.AutomaticallyRecycleOriginals);
        Assert.ThrowsExactly<ArgumentException>(() => model.SaveOutputOptions(true, "../{name}"));
        settings.FailSave = true;
        Assert.ThrowsExactly<IOException>(() => model.SaveAutomaticallyRecycleOriginals(false));
        Assert.IsTrue(model.AutomaticallyRecycleOriginals);
        Assert.ThrowsExactly<IOException>(() => model.SaveOutputOptions(false, "{name}-other"));
        Assert.IsTrue(model.SaveAsNewFile);
        Assert.AreEqual("{name}-other", model.FilenameTemplate);
    }

    [TestMethod]
    public async Task AuxiliaryRemovalRequiresConfirmationAndCapturesSetting()
    {
        ControlledOptimizer optimizer = new();
        MemorySettings settings = new() { Output = new(true, OutputOptions.DefaultTemplate) };
        MainPageViewModel model = new(optimizer, settings, Text);
        Assert.ThrowsExactly<InvalidOperationException>(() => model.SaveRemoveAuxiliaryImages(true));
        Assert.IsFalse(model.RemoveAuxiliaryImages);
        model.SaveRemoveAuxiliaryImages(true, confirmed: true);
        model.Submit(["first.jpg"]);
        model.SaveRemoveAuxiliaryImages(false);
        model.Submit(["second.jpg"]);
        Assert.IsTrue(optimizer.Calls[0].Output!.RemoveAuxiliaryImages);
        optimizer.Complete();
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(optimizer.Calls[1].Output!.RemoveAuxiliaryImages);
        optimizer.Complete();
        await model.WhenIdleAsync();

        model.SaveRemoveAuxiliaryImages(true, confirmed: true);
        model.SaveOutputOptions(false, OutputOptions.DefaultTemplate);
        Assert.IsFalse(model.SaveAsNewFile);
        Assert.IsTrue(settings.Output.RemoveAuxiliaryImages);
    }

    [TestMethod]
    public void LossyReplacementStillRequiresConfirmationWithAuxiliaryRemovalEnabled()
    {
        MemorySettings settings = new() { Output = new(true, OutputOptions.DefaultTemplate) };
        MainPageViewModel model = new(new ControlledOptimizer(), settings, Text);
        model.SaveRemoveAuxiliaryImages(true, confirmed: true);
        model.SavePreset(OptimizationPreset.HighQuality);
        Assert.ThrowsExactly<InvalidOperationException>(() => model.SaveOutputOptions(false, OutputOptions.DefaultTemplate));
        model.SaveOutputOptions(false, OutputOptions.DefaultTemplate, confirmed: true);
        Assert.IsFalse(model.SaveAsNewFile);
        Assert.IsTrue(settings.Output.RemoveAuxiliaryImages);
    }

    [TestMethod]
    public async Task AuxiliaryRemovalKeepsOriginalFromAutomaticRecyclingButAllowsManualRecycling()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MainPageViewModel model = new(optimizer,
            new MemorySettings { Output = new(true, OutputOptions.DefaultTemplate, true, true) }, Text, recycler);
        string path = Path.GetFullPath("gain-map.jpg");
        model.Submit([path]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", path + ".new", Evidence(), true));
        await model.WhenIdleAsync();
        Assert.IsEmpty(recycler.Paths);
        Assert.IsFalse(model.Submissions[0].OriginalRecycled);
        StringAssert.Contains(model.Submissions[0].Detail, "AuxiliaryOriginalRetained");
        Assert.IsTrue(model.CanDeleteOriginals);
        Task deletion = model.DeleteOriginalsAsync(model.GetDeletableOriginals());
        await recycler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        recycler.Complete();
        await deletion;
        CollectionAssert.AreEqual(new[] { path }, recycler.Paths);
        Assert.IsTrue(model.Submissions[0].OriginalRecycled);
    }

    [TestMethod]
    public async Task AutomaticRecycleCapturesSettingsAndWaitsForRecycling()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MemorySettings settings = new() { Output = new(true, OutputOptions.DefaultTemplate) };
        MainPageViewModel model = new(optimizer, settings, Text, recycler);
        string first = Path.GetFullPath("first.png");
        string second = Path.GetFullPath("second.png");
        model.SaveAutomaticallyRecycleOriginals(true);
        model.Submit([first]);
        model.SaveAutomaticallyRecycleOriginals(false);
        model.Submit([second]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", first + ".new", Evidence()));
        await recycler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(model.Submissions[0].IsCompleted);
        Assert.IsFalse(model.WhenIdleAsync().IsCompleted);
        model.ClearCompleted();
        Assert.HasCount(2, model.Submissions);
        recycler.Complete();
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", second + ".new", Evidence()));
        await model.WhenIdleAsync();
        CollectionAssert.AreEqual(new[] { first }, recycler.Paths);
        Assert.IsTrue(model.Submissions[0].OriginalRecycled);
        Assert.IsFalse(model.Submissions[1].OriginalRecycled);
        Assert.IsTrue(model.CanDeleteOriginals);
    }

    [TestMethod]
    public async Task AutomaticRecycleFailureIsReportedAndOriginalRemainsEligible()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MainPageViewModel model = new(optimizer, new MemorySettings { Output = new(true, OutputOptions.DefaultTemplate, true) }, Text, recycler);
        string first = Path.GetFullPath("first.png");
        model.Submit([first]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", first + ".new", Evidence()));
        await recycler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        recycler.Fail(new IOException("changed"));
        await model.WhenIdleAsync();
        Assert.IsFalse(model.Submissions[0].OriginalRecycled);
        StringAssert.Contains(model.Submissions[0].Detail, "changed");
        Assert.AreEqual("RecycleSomeFailed", model.Error);
        Assert.IsTrue(model.CanDeleteOriginals);
    }

    [TestMethod]
    public async Task AutomaticRecycleSkipsOtherResultsAndReportsMissingEvidence()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MainPageViewModel model = new(optimizer, new MemorySettings { Output = new(true, OutputOptions.DefaultTemplate, true) }, Text, recycler);
        string first = Path.GetFullPath("first.png");
        string second = Path.GetFullPath("second.png");
        model.Submit([first, second]);
        optimizer.Complete(new(OptimizationStatus.NotSmaller, 100, 100, "Not smaller"));
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", second + ".new"));
        await model.WhenIdleAsync();
        Assert.IsEmpty(recycler.Paths);
        StringAssert.Contains(model.Submissions[1].Detail, "RecycleEvidenceMissing");
        Assert.AreEqual("RecycleSomeFailed", model.Error);
    }

    [TestMethod]
    public async Task AutomaticRecycleProtectsAnotherResultsOutput()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MainPageViewModel model = new(optimizer, new MemorySettings { Output = new(true, OutputOptions.DefaultTemplate) }, Text, recycler);
        string first = Path.GetFullPath("first.png");
        string second = Path.GetFullPath("first-optimized.png");
        model.Submit([first]);
        model.SaveAutomaticallyRecycleOriginals(true);
        model.Submit([second]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", second, Evidence()));
        await optimizer.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        optimizer.Complete(new(OptimizationStatus.Optimized, 80, 60, "Saved", second + ".new", Evidence()));
        await model.WhenIdleAsync();
        Assert.IsEmpty(recycler.Paths);
        StringAssert.Contains(model.Submissions[1].Detail, "RecycleOutputProtected");
        Assert.AreEqual("RecycleSomeFailed", model.Error);
    }

    [TestMethod]
    public async Task AutomaticRecycleDoesNotRunForReplacementOrDuringShutdown()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MainPageViewModel model = new(optimizer, new MemorySettings { Output = new(false, OutputOptions.DefaultTemplate, true) }, Text, recycler);
        model.Submit(["first.png"]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", "first-new.png", Evidence()));
        await model.WhenIdleAsync();
        model.SaveOutputOptions(true, OutputOptions.DefaultTemplate);
        model.Submit(["second.png"]);
        Task stopped = model.StopAsync();
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", "second-new.png", Evidence()));
        await stopped;
        Assert.IsEmpty(recycler.Paths);
    }

    [TestMethod]
    public async Task ClosingWaitsForAutomaticRecyclingAlreadyInProgress()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MainPageViewModel model = new(optimizer, new MemorySettings { Output = new(true, OutputOptions.DefaultTemplate, true) }, Text, recycler);
        string path = Path.GetFullPath("first.png");
        model.Submit([path]);
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", path + ".new", Evidence()));
        await recycler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task stopped = model.StopAsync();
        Assert.IsFalse(stopped.IsCompleted);
        recycler.Complete();
        await stopped;
        Assert.IsTrue(model.Submissions[0].OriginalRecycled);
    }

    [TestMethod]
    public async Task RetryUsesCurrentAutomaticRecycleSetting()
    {
        ControlledOptimizer optimizer = new();
        ControlledRecycler recycler = new();
        MainPageViewModel model = new(optimizer, new MemorySettings { Output = new(true, OutputOptions.DefaultTemplate) }, Text, recycler);
        string path = Path.GetFullPath("retry.png");
        model.Submit([path]);
        optimizer.Complete(new(OptimizationStatus.NotSmaller, 100, 100, "Not smaller"));
        await model.WhenIdleAsync();
        model.SaveAutomaticallyRecycleOriginals(true);
        model.Retry();
        optimizer.Complete(new(OptimizationStatus.Optimized, 100, 80, "Saved", path + ".new", Evidence()));
        await recycler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        recycler.Complete();
        await model.WhenIdleAsync();
        CollectionAssert.AreEqual(new[] { path }, recycler.Paths);
        Assert.IsTrue(model.Submissions[0].OriginalRecycled);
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
        List<bool> clearAvailability = [];
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.CanClearCompleted))
            {
                clearAvailability.Add(model.CanClearCompleted);
            }
        };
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
        Assert.IsFalse(model.CanClearCompleted);
        Assert.IsFalse(clearAvailability[^1]);
        model.ClearCompleted();
        model.Submit(["another.png"]);
        Assert.HasCount(2, model.Submissions);
        recycler.Complete();
        await deletion;
        Assert.IsTrue(model.CanClearCompleted);
        Assert.IsTrue(clearAvailability[^1]);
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
        "RunSizeBelowMinimum" => "<{0:N2}",
        "RunAverageEmpty" => "—",
        "RunAverageFormat" => "{0:N1}%",
        "RunStatisticsFormat" => "Size reduction: {0} MB | Average: {1}",
        "WatchActivityFormat" => "Queued: {0} | Processing: {1} | Processed: {2}",
        "ProcessingFormat" => "Processing {0}",
        "ErrorFormat" => "Error: {0}",
        "RecycleFailed" => "Could not recycle: {0}",
        "PresetResultFormat" => "{0}: {1}",
        _ => key
    };

    private sealed class MemorySettings : ISettingsStore
    {
        private bool minimizeOnClose;
        public bool LoadMinimizeOnClose() => minimizeOnClose;
        public void SaveMinimizeOnClose(bool enabled)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            minimizeOnClose = enabled;
        }

        private bool watchOutputNoticeDismissed;
        public bool LoadWatchOutputNoticeDismissed() => watchOutputNoticeDismissed;
        public void SaveWatchOutputNoticeDismissed(bool dismissed)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            watchOutputNoticeDismissed = dismissed;
        }

        private IReadOnlyList<WatchedFolderSettings> folders = [];
        public IReadOnlyList<WatchedFolderSettings> LoadWatchedFolders() => folders;
        public void SaveWatchedFolders(IReadOnlyList<WatchedFolderSettings> values)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            folders = values;
        }
        public MetadataOptions Metadata { get; set; } = MetadataOptions.Default;
        public bool FailSave { get; set; }
        public bool FailLoadOutput { get; set; }
        public OutputOptions Output { get; set; } = OutputOptions.Default;
        public OptimizationPreset Preset { get; set; }
        public AppTheme Theme { get; set; } = AppTheme.System;
        public AppTheme LoadAppTheme() => Theme;
        public void SaveAppTheme(AppTheme theme)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            Theme = theme;
        }
        public OptimizationPreset LoadPreset() => Preset;
        public void SavePreset(OptimizationPreset preset)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            Preset = preset;
        }
        public MetadataOptions LoadMetadataOptions() => Metadata;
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
        public void SaveMetadataOptions(MetadataOptions options)
        {
            if (FailSave)
            {
                throw new IOException("Cannot save settings");
            }
            Metadata = options;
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
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Paths { get; } = [];
        public Task RecycleAsync(string original, string output, RecycleEvidence evidence)
        {
            Paths.Add(original);
            Started.TrySetResult();
            return completion.Task;
        }
        public void Complete() => completion.SetResult();
        public void Fail(Exception exception) => completion.SetException(exception);
    }
}
