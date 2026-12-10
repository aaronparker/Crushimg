using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageOptimizer.Core;
using ImageOptimizer.Services;

namespace ImageOptimizer.ViewModels;

public sealed partial class MainPageViewModel : ObservableObject
{
    private readonly IImageOptimizationService optimizer;
    private readonly ISettingsStore settings;
    private readonly Func<string, string> text;
    private readonly IOriginalRecycler recycler;
    private readonly IProcessPriorityService priorityService;
    private string policyWarning = "";
    private string applicationWarning = "";
    private readonly Queue<Submission> pending = new();
    private readonly HashSet<string> submitted = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource cancellation = new();
    private Task worker = Task.CompletedTask;
    private Task recycling = Task.CompletedTask;
    private bool pumping;
    private bool deleting;
    private decimal runBytesReduced;
    private double runPercentageTotal;
    private long runOptimizations;

    public MainPageViewModel(IImageOptimizationService optimizer, ISettingsStore settings, Func<string, string> text,
        IOriginalRecycler? recycler = null, IProcessPriorityService? priorityService = null,
        FolderWatchService? folderWatchService = null)
    {
        this.optimizer = optimizer;
        this.settings = settings;
        this.text = text;
        this.recycler = recycler ?? new OriginalRecycler();
        this.priorityService = priorityService ?? new ProcessPriorityService();
        this.folderWatchService = folderWatchService;
        WatchedFolders.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanAddDownloadsFolder));
            OnPropertyChanged(nameof(CanAddScreenshotsFolder));
        };
        Activity = text("Idle");
        try
        {
            AppTheme = settings.LoadAppTheme();
        }
        catch (Exception exception)
        {
            AppTheme = Services.AppTheme.System;
            ReportError(exception);
        }

        try
        {
            MetadataOptions metadata = settings.LoadMetadataOptions();
            RemovePngMetadata = metadata.RemovePngMetadata;
            RemoveJpegMetadata = metadata.RemoveJpegMetadata;
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }

        bool outputSettingsValid = false;
        try
        {
            OutputOptions output = settings.LoadOutputOptions();
            SaveAsNewFile = output.SaveAsNewFile;
            FilenameTemplate = output.FilenameTemplate;
            AutomaticallyRecycleOriginals = output.AutomaticallyRecycleOriginals;
            RemoveAuxiliaryImages = output.RemoveAuxiliaryImages;
            outputSettingsValid = true;
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }

        try
        {
            OptimizationPreset savedPreset = settings.LoadPreset();
            if (outputSettingsValid)
            {
                Preset = savedPreset;
            }
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }

        try
        {
            PreferredPriority = settings.LoadProcessPriority();
        }
        catch (Exception exception)
        {
            PreferredPriority = ProcessPriority.Normal;
            ReportError(exception);
        }

        RefreshPriority();
        LoadWatchedFolders();
        try
        {
            IsWatchOutputNoticeOpen = !settings.LoadWatchOutputNoticeDismissed();
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
        try
        {
            MinimizeOnClose = settings.LoadMinimizeOnClose();
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    public ObservableCollection<Submission> Submissions { get; } = [];
    public bool CanClearCompleted => !deleting && Submissions.Any(item => item.IsCompleted);
    public bool CanDeleteOriginals => IsAccepting && !pumping && !deleting && GetDeletableOriginals().Count > 0;
    public bool CanRetry => IsAccepting && !pumping && !deleting &&
        Submissions.Any(item => item.IsCompleted && !item.OriginalRecycled);

    [ObservableProperty]
    public partial bool RemovePngMetadata { get; set; }

    [ObservableProperty]
    public partial bool RemoveJpegMetadata { get; set; }

    [ObservableProperty]
    public partial bool SaveAsNewFile { get; set; }

    [ObservableProperty]
    public partial string FilenameTemplate { get; set; } = OutputOptions.DefaultTemplate;

    [ObservableProperty]
    public partial bool AutomaticallyRecycleOriginals { get; set; }

    [ObservableProperty]
    public partial bool RemoveAuxiliaryImages { get; set; }

    [ObservableProperty]
    public partial bool MinimizeOnClose { get; private set; }

    [ObservableProperty]
    public partial bool IsMinimizeOnCloseAvailable { get; set; } = true;

    public bool ShouldMinimizeOnClose =>
        MinimizeOnClose && IsAccepting && WatchedFolders.Any(folder => folder.IsEnabled);

    [ObservableProperty]
    public partial OptimizationPreset Preset { get; set; }

    [ObservableProperty]
    public partial AppTheme AppTheme { get; set; } = AppTheme.System;

    [ObservableProperty]
    public partial ProcessPriority PreferredPriority { get; set; } = ProcessPriority.Normal;

    [ObservableProperty]
    public partial ProcessPriority EffectivePriority { get; set; } = ProcessPriority.Normal;

    [ObservableProperty]
    public partial ProcessPriority SelectedPriority { get; set; } = ProcessPriority.Normal;

    [ObservableProperty]
    public partial bool PriorityManaged { get; set; }

    [ObservableProperty]
    public partial string PriorityStatus { get; set; } = "";

    [ObservableProperty]
    public partial string PriorityWarning { get; set; } = "";

    [ObservableProperty]
    public partial bool IsAccepting { get; set; } = true;

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    [ObservableProperty]
    public partial string Activity { get; set; } = "";

    public string RunStatistics
    {
        get
        {
            string size = runBytesReduced is > 0 and < 10000
                ? string.Format(CultureInfo.CurrentCulture, text("RunSizeBelowMinimum"), 0.01m)
                : (runBytesReduced / 1000000m).ToString("N2", CultureInfo.CurrentCulture);
            string average = runOptimizations == 0
                ? text("RunAverageEmpty")
                : string.Format(CultureInfo.CurrentCulture, text("RunAverageFormat"), runPercentageTotal / runOptimizations);
            return string.Format(CultureInfo.CurrentCulture, text("RunStatisticsFormat"), size, average);
        }
    }

    public void SaveMetadataOptions(bool removePng, bool removeJpeg)
    {
        settings.SaveMetadataOptions(new MetadataOptions(removePng, removeJpeg));
        RemovePngMetadata = removePng;
        RemoveJpegMetadata = removeJpeg;
    }

    public void SaveMinimizeOnClose(bool enabled)
    {
        settings.SaveMinimizeOnClose(enabled);
        MinimizeOnClose = enabled;
    }

    public void SaveAppTheme(AppTheme theme)
    {
        if (!Enum.IsDefined(theme))
        {
            throw new ArgumentOutOfRangeException(nameof(theme));
        }

        settings.SaveAppTheme(theme);
        AppTheme = theme;
    }

    public void RefreshPriority()
    {
        ProcessPriorityPolicy policy = priorityService.ReadPolicy();
        if (policy.Kind == ProcessPriorityPolicyKind.Invalid)
        {
            policyWarning = text("ProcessPriorityInvalidPolicyWarning");
        }
        else if (policy.Kind == ProcessPriorityPolicyKind.ReadFailure)
        {
            policyWarning = text("ProcessPriorityReadWarning");
        }
        else
        {
            policyWarning = "";
        }

        ProcessPriority requested;
        if (policy.EnforcedPriority is ProcessPriority enforced)
        {
            PriorityManaged = true;
            requested = enforced;
            SelectedPriority = enforced;
            PriorityStatus = text("ProcessPriorityManaged");
        }
        else
        {
            PriorityManaged = false;
            requested = PreferredPriority;
            SelectedPriority = PreferredPriority;
            PriorityStatus = "";
        }

        ProcessPriorityApplicationResult result = priorityService.ApplyAndRead(requested);
        EffectivePriority = result.EffectivePriority;
        if (result.Failure is null)
        {
            applicationWarning = "";
        }
        else
        {
            string effectiveName = text(result.EffectivePriority == ProcessPriority.Low
                ? "EffectivePriorityLow"
                : "EffectivePriorityNormal");
            applicationWarning = string.Format(CultureInfo.CurrentCulture,
                text("ProcessPriorityApplicationWarning"), effectiveName);
            Trace.TraceError("Process priority application failed. Effective priority: {0}. {1}",
                effectiveName, result.Failure);
        }

        UpdatePriorityWarning();
    }

    public void SaveProcessPriority(ProcessPriority priority)
    {
        if (!Enum.IsDefined(priority))
        {
            throw new ArgumentOutOfRangeException(nameof(priority));
        }

        RefreshPriority();
        if (PriorityManaged)
        {
            return;
        }

        settings.SaveProcessPriority(priority);
        PreferredPriority = priority;
        ProcessPriorityApplicationResult result = priorityService.ApplyAndRead(priority);
        EffectivePriority = result.EffectivePriority;
        if (result.Failure is null)
        {
            applicationWarning = "";
        }
        else
        {
            string effectiveName = text(result.EffectivePriority == ProcessPriority.Low
                ? "EffectivePriorityLow"
                : "EffectivePriorityNormal");
            applicationWarning = string.Format(CultureInfo.CurrentCulture,
                text("ProcessPriorityApplicationWarning"), effectiveName);
            Trace.TraceError("Process priority application failed. Effective priority: {0}. {1}",
                effectiveName, result.Failure);
        }
        UpdatePriorityWarning();
    }

    private void UpdatePriorityWarning()
    {
        PriorityWarning = string.Join(Environment.NewLine,
            new[] { policyWarning, applicationWarning }.Where(value => !string.IsNullOrEmpty(value)));
    }

    private MetadataPolicy MetadataPolicyForPath(string path)
    {
        string extension = System.IO.Path.GetExtension(path);
        bool remove = extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || extension.Equals(".apng", StringComparison.OrdinalIgnoreCase)
            ? RemovePngMetadata :
            extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".mpo", StringComparison.OrdinalIgnoreCase)
                ? RemoveJpegMetadata : false;
        return remove ? MetadataPolicy.RemoveNonessential : MetadataPolicy.Preserve;
    }

    public bool RequiresLossyConfirmation(OptimizationPreset preset, bool saveAsNewFile) =>
        preset != OptimizationPreset.Lossless && !saveAsNewFile &&
        (Preset == OptimizationPreset.Lossless || SaveAsNewFile);

    public void SavePreset(OptimizationPreset preset, bool confirmed = false)
    {
        if (RequiresLossyConfirmation(preset, SaveAsNewFile) && !confirmed)
        {
            throw new InvalidOperationException(text("LossyConfirmationRequired"));
        }

        settings.SavePreset(preset);
        Preset = preset;
    }

    public void SaveOutputOptions(bool saveAsNewFile, string template, bool confirmed = false)
    {
        if (!OutputOptions.IsValidTemplate(template))
        {
            throw new ArgumentException(text("InvalidTemplate"));
        }

        if (RequiresLossyConfirmation(Preset, saveAsNewFile) && !confirmed)
        {
            throw new InvalidOperationException(text("LossyConfirmationRequired"));
        }

        settings.SaveOutputOptions(new OutputOptions(saveAsNewFile, template, AutomaticallyRecycleOriginals, RemoveAuxiliaryImages));
        SaveAsNewFile = saveAsNewFile;
        FilenameTemplate = template;
    }

    public void SaveAutomaticallyRecycleOriginals(bool enabled)
    {
        settings.SaveOutputOptions(new OutputOptions(SaveAsNewFile, FilenameTemplate, enabled, RemoveAuxiliaryImages));
        AutomaticallyRecycleOriginals = enabled;
    }

    public void SaveRemoveAuxiliaryImages(bool enabled, bool confirmed = false)
    {
        if (enabled && !RemoveAuxiliaryImages && !confirmed)
        {
            throw new InvalidOperationException(text("AuxiliaryConfirmationRequired"));
        }

        settings.SaveOutputOptions(new OutputOptions(SaveAsNewFile, FilenameTemplate, AutomaticallyRecycleOriginals, enabled));
        RemoveAuxiliaryImages = enabled;
    }

    // Called on the UI thread; each submission captures its own policy before work starts.
    public void Submit(IEnumerable<string> paths)
    {
        if (!IsAccepting || deleting)
        {
            Error = text(deleting ? "RecyclingInProgress" : "Closing");
            return;
        }

        foreach (string input in paths)
        {
            try
            {
                string path = System.IO.Path.GetFullPath(input);
                if (!submitted.Add(path))
                {
                    continue;
                }

                Submission submission = new(path, MetadataPolicyForPath(path), text,
                    new OutputOptions(SaveAsNewFile, FilenameTemplate, AutomaticallyRecycleOriginals, RemoveAuxiliaryImages), Preset);
                Submissions.Add(submission);
                pending.Enqueue(submission);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                ReportError(exception);
            }
        }

        StartPumpIfIdle();
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanDeleteOriginals));
    }

    public void Retry()
    {
        if (!CanRetry)
        {
            return;
        }

        foreach (Submission submission in Submissions.Where(item => item.IsCompleted && !item.OriginalRecycled)
            .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase).Select(group => group.Last()))
        {
            submission.PrepareForRetry(
                MetadataPolicyForPath(submission.Path),
                new OutputOptions(SaveAsNewFile, FilenameTemplate, AutomaticallyRecycleOriginals, RemoveAuxiliaryImages),
                Preset,
                text);
            pending.Enqueue(submission);
        }

        worker = PumpAsync();
        OnPropertyChanged(nameof(CanClearCompleted));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanDeleteOriginals));
    }

    public void ClearCompleted()
    {
        if (deleting)
        {
            return;
        }

        foreach (Submission submission in Submissions.Where(item => item.IsCompleted).ToArray())
        {
            Submissions.Remove(submission);
            if (!Submissions.Any(item => string.Equals(item.Path, submission.Path, StringComparison.OrdinalIgnoreCase)))
            {
                submitted.Remove(submission.Path);
            }
        }
        OnPropertyChanged(nameof(CanClearCompleted));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanDeleteOriginals));
    }

    public async Task StopAsync()
    {
        IsAccepting = false;
        Activity = text("Closing");
        cancellation.Cancel();
        Task stopWatching = folderWatchService?.StopAsync() ?? Task.CompletedTask;
        if (!pumping && pending.Count > 0)
        {
            worker = PumpAsync();
        }
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanDeleteOriginals));
        await Task.WhenAll(worker, recycling, stopWatching);
    }

    public Task WhenIdleAsync() => worker;

    public List<Submission> GetDeletableOriginals()
    {
        HashSet<string> outputs = Submissions
            .Where(item => item.OutputPath is not null)
            .Select(item => item.OutputPath!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Submissions.Where(item => item.IsCompleted && item.OutputPath is not null &&
            item.RecycleEvidence is not null && !item.OriginalRecycled && !outputs.Contains(item.Path)).ToList();
    }

    public Task DeleteOriginalsAsync(IReadOnlyList<Submission> requested)
    {
        if (!CanDeleteOriginals)
        {
            throw new InvalidOperationException(text("RecycleUnavailable"));
        }

        HashSet<Submission> eligible = GetDeletableOriginals().ToHashSet();
        if (requested.Count == 0 || requested.Any(item => !eligible.Contains(item)))
        {
            throw new InvalidOperationException(text("RecycleUnavailable"));
        }

        deleting = true;
        OnPropertyChanged(nameof(CanClearCompleted));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanDeleteOriginals));
        recycling = RecycleAsync(requested);
        return recycling;
    }

    private async Task RecycleAsync(IReadOnlyList<Submission> requested)
    {
        try
        {
            foreach (Submission item in requested)
            {
                if (!IsAccepting)
                {
                    break;
                }

                await RecycleItemAsync(item);
            }
        }
        finally
        {
            deleting = false;
            OnPropertyChanged(nameof(CanClearCompleted));
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(CanDeleteOriginals));
            StartPumpIfIdle();
        }
    }

    private async Task RecycleItemAsync(Submission item)
    {
        try
        {
            await recycler.RecycleAsync(item.Path, item.OutputPath!, item.RecycleEvidence!);
            item.OriginalRecycled = true;
            string message = item.Preset != OptimizationPreset.Lossless
                ? item.MetadataPolicy == MetadataPolicy.RemoveNonessential ? "OriginalRecycledLossyRemoval" : "OriginalRecycledLossy"
                : item.MetadataPolicy == MetadataPolicy.RemoveNonessential ? "OriginalRecycledRemoval" : "OriginalRecycled";
            string detail = string.Format(CultureInfo.CurrentCulture, text(message), System.IO.Path.GetFileName(item.OutputPath));
            item.Detail = string.Format(CultureInfo.CurrentCulture, text("PresetResultFormat"), text("PresetResult" + item.Preset), detail);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           OperationCanceledException or System.ComponentModel.Win32Exception or
                                           System.Runtime.InteropServices.COMException or ArgumentException or
                                           NotSupportedException or System.Security.SecurityException)
        {
            item.Detail += " " + string.Format(CultureInfo.CurrentCulture, text("RecycleFailed"), exception.Message);
            Error = text("RecycleSomeFailed");
        }
    }

    public void ReportError(Exception exception)
    {
        Trace.TraceError(exception.ToString());
        Error = string.Format(CultureInfo.CurrentCulture, text("ErrorFormat"), exception.Message);
    }

    private async Task PumpAsync()
    {
        pumping = true;
        try
        {
            RefreshPriority();
            while (pending.TryDequeue(out Submission? submission))
            {
                if (submission.IsCompleted)
                {
                    FinishWatchSubmission(submission);
                    continue;
                }
                if (cancellation.IsCancellationRequested)
                {
                    MarkCancelled(submission, "CancelledDetail");
                    FinishWatchSubmission(submission);
                    continue;
                }

                OptimizationResult result;
                try
                {
                    bool ready = true;
                    if (submission.WatchArrival is WatchArrival arrival)
                    {
                        submission.Status = text("WatchWaitingForFile");
                        Activity = string.Format(CultureInfo.CurrentCulture, text("WatchWaitingFormat"), submission.Name);
                        ready = await arrival.Readiness;
                        if (arrival.Token.IsCancellationRequested || submission.IsCompleted)
                        {
                            MarkCancelled(submission, "WatchPendingCancelled");
                            FinishWatchSubmission(submission);
                            continue;
                        }
                        if (folderWatchService!.IsGenerated(submission.Path))
                        {
                            submission.IsCompleted = true;
                            Submissions.Remove(submission);
                            if (!Submissions.Any(item => string.Equals(item.Path, submission.Path, StringComparison.OrdinalIgnoreCase)))
                            {
                                submitted.Remove(submission.Path);
                            }
                            FinishWatchSubmission(submission);
                            continue;
                        }
                    }
                    if (ready)
                    {
                        submission.IsProcessing = true;
                        submission.Status = text("Processing");
                        Activity = string.Format(CultureInfo.CurrentCulture, text("ProcessingFormat"), submission.Name);
                        UpdateWatchCounts();
                        result = await optimizer.OptimizeAsync(submission.Path, submission.MetadataPolicy, cancellation.Token, submission.OutputOptions, submission.Preset);
                    }
                    else
                    {
                        result = new(OptimizationStatus.Failed, 0, 0, text("WatchReadinessTimeout"));
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    result = new(OptimizationStatus.Cancelled, 0, 0, text("CancelledDetail"));
                }
                catch (Exception exception)
                {
                    ReportError(exception);
                    result = new(OptimizationStatus.Failed, 0, 0, exception.Message);
                }

                submission.Status = text(result.Status.ToString());
                submission.ResultStatus = result.Status;
                submission.Detail = string.Format(CultureInfo.CurrentCulture, text("PresetResultFormat"),
                    text("PresetResult" + submission.Preset), result.Detail);
                submission.OutputPath = result.OutputPath;
                submission.RecycleEvidence = result.RecycleEvidence;
                submission.OriginalSize = FormatBytes(result.OriginalBytes);
                submission.ResultSize = FormatBytes(result.ResultBytes);
                long savings = Math.Max(0, result.OriginalBytes - result.ResultBytes);
                double percentage = result.OriginalBytes > 0 ? 100.0 * savings / result.OriginalBytes : 0;
                submission.Savings = string.Format(CultureInfo.CurrentCulture, text("SavingsFormat"), savings, percentage);
                if (result.Status == OptimizationStatus.Optimized)
                {
                    runBytesReduced += savings;
                    runPercentageTotal += percentage;
                    runOptimizations++;
                    OnPropertyChanged(nameof(RunStatistics));
                }
                if (submission.OutputOptions.SaveAsNewFile && submission.OutputOptions.AutomaticallyRecycleOriginals &&
                    result.AuxiliaryImageRemoved)
                {
                    submission.Detail += " " + text("AuxiliaryOriginalRetained");
                }
                if (IsAccepting && submission.OutputOptions.SaveAsNewFile &&
                    submission.OutputOptions.AutomaticallyRecycleOriginals && result.Status == OptimizationStatus.Optimized &&
                    !result.AuxiliaryImageRemoved)
                {
                    if (submission.OutputPath is null || submission.RecycleEvidence is null)
                    {
                        submission.Detail += " " + text("RecycleEvidenceMissing");
                        Error = text("RecycleSomeFailed");
                    }
                    else if (Submissions.Any(item => string.Equals(item.OutputPath, submission.Path, StringComparison.OrdinalIgnoreCase)))
                    {
                        submission.Detail += " " + text("RecycleOutputProtected");
                        Error = text("RecycleSomeFailed");
                    }
                    else
                    {
                        await RecycleItemAsync(submission);
                    }
                }
                submission.IsCompleted = true;
                CountProcessedWatchSubmission(submission);
                FinishWatchSubmission(submission);
                OnPropertyChanged(nameof(CanClearCompleted));
            }
        }
        finally
        {
            pumping = false;
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(CanDeleteOriginals));
            if (IsAccepting)
            {
                Activity = text("Idle");
            }
        }
    }

    private string FormatBytes(long bytes) =>
        string.Format(CultureInfo.CurrentCulture, text("BytesFormat"), bytes);
}
