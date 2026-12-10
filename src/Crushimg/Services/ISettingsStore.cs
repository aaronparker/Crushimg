using ImageOptimizer.Core;

namespace ImageOptimizer.Services;

public sealed record MetadataOptions(bool RemovePngMetadata, bool RemoveJpegMetadata)
{
    public static MetadataOptions Default { get; } = new(false, false);
}

public enum AppTheme
{
    Light,
    Dark,
    System
}

public enum ProcessPriority
{
    Normal,
    Low
}

public sealed record WatchedFolderSettings(string Path, bool IsEnabled = true);

public interface ISettingsStore
{
    bool LoadMinimizeOnClose() => false;

    void SaveMinimizeOnClose(bool enabled) =>
        throw new NotSupportedException("This settings store does not support minimize on close.");

    bool LoadWatchOutputNoticeDismissed() => false;

    void SaveWatchOutputNoticeDismissed(bool dismissed) =>
        throw new NotSupportedException("This settings store does not support notice dismissal.");

    IReadOnlyList<WatchedFolderSettings> LoadWatchedFolders() => [];

    void SaveWatchedFolders(IReadOnlyList<WatchedFolderSettings> folders) =>
        throw new NotSupportedException("This settings store does not support watched folders.");

    AppTheme LoadAppTheme();

    void SaveAppTheme(AppTheme theme);

    MetadataOptions LoadMetadataOptions();

    void SaveMetadataOptions(MetadataOptions options);

    OptimizationPreset LoadPreset();

    void SavePreset(OptimizationPreset preset);

    OutputOptions LoadOutputOptions();

    void SaveOutputOptions(OutputOptions options);

    WindowPlacement? LoadWindowPlacement();

    void SaveWindowPlacement(WindowPlacement placement);

    ProcessPriority LoadProcessPriority()
    {
        return ProcessPriority.Normal;
    }

    void SaveProcessPriority(ProcessPriority priority)
    {
    }
}
