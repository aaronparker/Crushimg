using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageOptimizer.Services;

namespace ImageOptimizer.ViewModels;

public sealed partial class WatchedFolder(string path, bool enabled, Func<string, string> text) : ObservableObject
{
    public string Path { get; } = path;
    public override string ToString() => Path;
    public string RemoveAutomationName =>
        string.Format(CultureInfo.CurrentCulture, text("WatchRemoveAutomationFormat"), Path);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EnabledLabel))]
    public partial bool IsEnabled { get; set; } = enabled;

    public string EnabledLabel => text(IsEnabled ? "WatchEnabled" : "WatchDisabled");

    [ObservableProperty]
    public partial string Status { get; set; } = text(enabled ? "WatchUnavailable" : "WatchDisabled");

    [ObservableProperty]
    public partial string Detail { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Activity))]
    public partial int QueuedCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Activity))]
    public partial int ProcessingCount { get; set; }

    public string Activity => string.Format(CultureInfo.CurrentCulture, text("WatchActivityFormat"),
        QueuedCount, ProcessingCount);

    public WatchedFolderSettings Settings => new(Path, IsEnabled);
}
