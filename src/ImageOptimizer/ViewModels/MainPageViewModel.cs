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
    private readonly Queue<Submission> pending = new();
    private readonly HashSet<string> submitted = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource cancellation = new();
    private Task worker = Task.CompletedTask;
    private bool pumping;

    public MainPageViewModel(IImageOptimizationService optimizer, ISettingsStore settings, Func<string, string> text)
    {
        this.optimizer = optimizer;
        this.settings = settings;
        this.text = text;
        Activity = text("Idle");
        try
        {
            RemoveMetadata = settings.Load() == MetadataPolicy.RemoveNonessential;
        }
        catch (Exception exception)
        {
            ReportError(exception);
        }
    }

    public ObservableCollection<Submission> Submissions { get; } = [];

    [ObservableProperty]
    public partial bool RemoveMetadata { get; set; }

    [ObservableProperty]
    public partial bool IsAccepting { get; set; } = true;

    [ObservableProperty]
    public partial string Error { get; set; } = "";

    [ObservableProperty]
    public partial string Activity { get; set; } = "";

    public void SaveMetadataPolicy(bool remove)
    {
        MetadataPolicy policy = remove ? MetadataPolicy.RemoveNonessential : MetadataPolicy.Preserve;
        settings.Save(policy);
        RemoveMetadata = remove;
    }

    // Called on the UI thread; each submission captures its own policy before work starts.
    public void Submit(IEnumerable<string> paths)
    {
        if (!IsAccepting)
        {
            Error = text("Closing");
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

                Submission submission = new(path,
                    RemoveMetadata ? MetadataPolicy.RemoveNonessential : MetadataPolicy.Preserve, text);
                Submissions.Add(submission);
                pending.Enqueue(submission);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                ReportError(exception);
            }
        }

        if (!pumping)
        {
            worker = PumpAsync();
        }
    }

    public void ClearCompleted()
    {
        foreach (Submission submission in Submissions.Where(item => item.IsCompleted).ToArray())
        {
            submitted.Remove(submission.Path);
            Submissions.Remove(submission);
        }
    }

    public async Task StopAsync()
    {
        IsAccepting = false;
        Activity = text("Closing");
        cancellation.Cancel();
        await worker;
    }

    public Task WhenIdleAsync() => worker;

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
            while (pending.TryDequeue(out Submission? submission))
            {
                if (cancellation.IsCancellationRequested)
                {
                    submission.Status = text("Cancelled");
                    submission.Detail = text("CancelledDetail");
                    submission.IsCompleted = true;
                    continue;
                }

                submission.Status = text("Processing");
                Activity = string.Format(CultureInfo.CurrentCulture, text("ProcessingFormat"), submission.Name);
                OptimizationResult result;
                try
                {
                    result = await optimizer.OptimizeAsync(submission.Path, submission.MetadataPolicy, cancellation.Token);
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
                submission.Detail = result.Detail;
                submission.OriginalSize = FormatBytes(result.OriginalBytes);
                submission.ResultSize = FormatBytes(result.ResultBytes);
                long savings = Math.Max(0, result.OriginalBytes - result.ResultBytes);
                double percentage = result.OriginalBytes > 0 ? 100.0 * savings / result.OriginalBytes : 0;
                submission.Savings = string.Format(CultureInfo.CurrentCulture, text("SavingsFormat"), savings, percentage);
                submission.IsCompleted = true;
            }
        }
        finally
        {
            pumping = false;
            if (IsAccepting)
            {
                Activity = text("Idle");
            }
        }
    }

    private string FormatBytes(long bytes) =>
        string.Format(CultureInfo.CurrentCulture, text("BytesFormat"), bytes);
}
