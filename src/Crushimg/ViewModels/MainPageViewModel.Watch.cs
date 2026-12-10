using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageOptimizer.Core;
using ImageOptimizer.Services;

namespace ImageOptimizer.ViewModels;

public sealed partial class MainPageViewModel
{
    private readonly FolderWatchService? folderWatchService;
    private Func<Action, bool>? watchDispatcher;
    private bool watchingStarted;

    public ObservableCollection<WatchedFolder> WatchedFolders { get; } = [];

    public string? DownloadsFolderPath { get; private set; }
    public string? ScreenshotsFolderPath { get; private set; }
    public bool CanAddDownloadsFolder => CanAddQuickFolder(DownloadsFolderPath);
    public bool CanAddScreenshotsFolder => CanAddQuickFolder(ScreenshotsFolderPath);

    public void SetQuickWatchFolders(string? downloads, string? screenshots)
    {
        DownloadsFolderPath = downloads is null ? null : FolderWatchService.NormalizePath(downloads);
        ScreenshotsFolderPath = screenshots is null ? null : FolderWatchService.NormalizePath(screenshots);
        foreach (WatchedFolder folder in WatchedFolders)
        {
            UpdateWatchFolderIcon(folder);
        }
        OnPropertyChanged(nameof(CanAddDownloadsFolder));
        OnPropertyChanged(nameof(CanAddScreenshotsFolder));
    }

    private void UpdateWatchFolderIcon(WatchedFolder folder)
    {
        folder.IconPath = string.Equals(folder.Path, DownloadsFolderPath, StringComparison.OrdinalIgnoreCase)
            ? "ms-appx:///Assets/fileicons/downloads.png"
            : string.Equals(folder.Path, ScreenshotsFolderPath, StringComparison.OrdinalIgnoreCase)
                ? "ms-appx:///Assets/fileicons/screenshots.png"
                : "ms-appx:///Assets/fileicons/folder.png";
    }

    private bool CanAddQuickFolder(string? path) => path is not null &&
        !WatchedFolders.Any(folder => string.Equals(folder.Path, path, StringComparison.OrdinalIgnoreCase));

    [ObservableProperty]
    public partial bool IsWatchOutputNoticeOpen { get; private set; } = true;

    public void DismissWatchOutputNotice()
    {
        settings.SaveWatchOutputNoticeDismissed(true);
        IsWatchOutputNoticeOpen = false;
    }

    private void LoadWatchedFolders()
    {
        if (folderWatchService is null)
        {
            return;
        }
        try
        {
            foreach (WatchedFolderSettings folder in settings.LoadWatchedFolders())
            {
                WatchedFolders.Add(new(folder.Path, folder.IsEnabled, text));
            }
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    public async Task StartWatchingAsync(Func<Action, bool> dispatch)
    {
        if (folderWatchService is null || watchingStarted || !IsAccepting)
        {
            return;
        }
        watchingStarted = true;
        watchDispatcher = dispatch;
        folderWatchService.Arrived += OnWatchArrival;
        folderWatchService.StatusChanged += OnWatchStatusChanged;
        await Task.WhenAll(WatchedFolders.Select(folder =>
            folderWatchService.ConfigureAsync(folder.Path, folder.IsEnabled)));
    }

    public async Task<WatchedFolder?> AddWatchedFolderAsync(string input)
    {
        if (!IsAccepting || folderWatchService is null)
        {
            throw new InvalidOperationException(text("Closing"));
        }
        string path = FolderWatchService.NormalizePath(input);
        WatchedFolder? existing = WatchedFolders.FirstOrDefault(folder =>
            string.Equals(folder.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }
        await FolderWatchService.ValidateFolderAsync(path);
        if (!IsAccepting)
        {
            return null;
        }
        // Recheck after the picker/access check in case another request added the folder.
        existing = WatchedFolders.FirstOrDefault(folder =>
            string.Equals(folder.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }
        WatchedFolder added = new(path, true, text);
        UpdateWatchFolderIcon(added);
        settings.SaveWatchedFolders(WatchedFolders.Select(folder => folder.Settings).Append(added.Settings).ToArray());
        WatchedFolders.Add(added);
        await folderWatchService.ConfigureAsync(path, true);
        return added;
    }

    public async Task SetWatchedFolderEnabledAsync(WatchedFolder folder, bool enabled)
    {
        if (!IsAccepting || folderWatchService is null || !WatchedFolders.Contains(folder))
        {
            throw new InvalidOperationException(text("WatchFolderUnavailable"));
        }
        if (folder.IsEnabled == enabled)
        {
            return;
        }
        settings.SaveWatchedFolders(WatchedFolders.Select(item =>
            ReferenceEquals(item, folder) ? new WatchedFolderSettings(item.Path, enabled) : item.Settings).ToArray());
        folder.IsEnabled = enabled;
        if (!enabled)
        {
            DiscardWatchPending(folder.Path);
        }
        await folderWatchService.ConfigureAsync(folder.Path, enabled);
    }

    public void RemoveWatchedFolder(WatchedFolder folder)
    {
        if (!IsAccepting || folderWatchService is null || !WatchedFolders.Contains(folder))
        {
            throw new InvalidOperationException(text("WatchFolderUnavailable"));
        }
        settings.SaveWatchedFolders(WatchedFolders.Where(item => !ReferenceEquals(item, folder))
            .Select(item => item.Settings).ToArray());
        folderWatchService.Remove(folder.Path);
        DiscardWatchPending(folder.Path);
        WatchedFolders.Remove(folder);
    }

    private void OnWatchArrival(WatchArrival arrival)
    {
        DispatchWatch(() => SubmitWatchArrival(arrival), arrival);
    }

    internal void SubmitWatchArrival(WatchArrival arrival)
    {
        if (!IsAccepting || arrival.Token.IsCancellationRequested ||
            !WatchedFolders.Any(folder => folder.IsEnabled &&
                string.Equals(folder.Path, arrival.FolderPath, StringComparison.OrdinalIgnoreCase)) ||
            folderWatchService!.IsGenerated(arrival.Path) ||
            Submissions.Any(item => !item.IsCompleted &&
                string.Equals(item.Path, arrival.Path, StringComparison.OrdinalIgnoreCase)))
        {
            folderWatchService!.CompleteArrival(arrival);
            return;
        }
        Submission submission = new(arrival.Path, MetadataPolicyForPath(arrival.Path), text,
            new(SaveAsNewFile, FilenameTemplate, AutomaticallyRecycleOriginals, RemoveAuxiliaryImages), Preset)
        {
            WatchArrival = arrival,
            WatchFolderPath = arrival.FolderPath
        };
        submitted.Add(arrival.Path);
        Submissions.Add(submission);
        pending.Enqueue(submission);
        UpdateWatchCounts();
        StartPumpIfIdle();
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanDeleteOriginals));
    }

    private void DispatchWatch(Action action, WatchArrival? arrival = null)
    {
        if (watchDispatcher is null || !watchDispatcher(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                if (arrival is not null)
                {
                    folderWatchService!.CompleteArrival(arrival);
                }
                ReportError(exception);
            }
        }))
        {
            Trace.TraceError("Folder monitoring could not dispatch an update because the UI is unavailable.");
            if (arrival is not null)
            {
                folderWatchService!.CompleteArrival(arrival);
            }
        }
    }

    private void OnWatchStatusChanged(string path) => DispatchWatch(() =>
    {
        if (!IsAccepting)
        {
            return;
        }
        WatchedFolder? folder = WatchedFolders.FirstOrDefault(item =>
            string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        FolderMonitoringStatus? status = folderWatchService!.GetStatus(path);
        if (folder is null || status is null)
        {
            return;
        }
        folder.Status = status.State is FolderMonitoringState.Watching or FolderMonitoringState.Disabled
            ? "" : text("Watch" + status.State);
        folder.Detail = string.IsNullOrEmpty(status.Detail) ? "" :
            string.Format(System.Globalization.CultureInfo.CurrentCulture, text("WatchMonitoringGap"), status.Detail);
        DiscardWatchPending(path, onlyCancelled: status.State == FolderMonitoringState.Watching);
    });

    private void DiscardWatchPending(string path, bool onlyCancelled = false)
    {
        foreach (Submission submission in Submissions.Where(item => !item.IsCompleted && !item.IsProcessing &&
            string.Equals(item.WatchFolderPath, path, StringComparison.OrdinalIgnoreCase) &&
            (!onlyCancelled || item.WatchArrival?.Token.IsCancellationRequested == true)))
        {
            submission.WatchArrival?.Cancel();
            MarkCancelled(submission, "WatchPendingCancelled");
        }
        UpdateWatchCounts();
    }

    private void MarkCancelled(Submission submission, string detailKey)
    {
        submission.Status = text("Cancelled");
        submission.Detail = text(detailKey);
        submission.IsProcessing = false;
        submission.IsCompleted = true;
        OnPropertyChanged(nameof(CanClearCompleted));
    }

    private void FinishWatchSubmission(Submission submission)
    {
        if (submission.WatchArrival is WatchArrival arrival)
        {
            folderWatchService!.CompleteArrival(arrival);
            submission.WatchArrival = null;
        }
        submission.IsProcessing = false;
        UpdateWatchCounts();
    }

    private void CountProcessedWatchSubmission(Submission submission)
    {
        if (!submission.IsProcessing || submission.ResultStatus == OptimizationStatus.Cancelled)
        {
            return;
        }
        WatchedFolder? folder = WatchedFolders.FirstOrDefault(item =>
            string.Equals(item.Path, submission.WatchFolderPath, StringComparison.OrdinalIgnoreCase));
        if (folder is not null)
        {
            folder.ProcessedCount++;
        }
    }

    private void UpdateWatchCounts()
    {
        foreach (WatchedFolder folder in WatchedFolders)
        {
            Submission[] jobs = Submissions.Where(item => !item.IsCompleted &&
                string.Equals(item.WatchFolderPath, folder.Path, StringComparison.OrdinalIgnoreCase)).ToArray();
            folder.QueuedCount = jobs.Count(item => !item.IsProcessing);
            folder.ProcessingCount = jobs.Count(item => item.IsProcessing);
        }
    }

    private void StartPumpIfIdle()
    {
        if (!pumping && !deleting && pending.Count > 0 && IsAccepting)
        {
            worker = PumpAsync();
        }
    }
}
