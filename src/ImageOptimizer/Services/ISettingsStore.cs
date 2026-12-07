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

public interface ISettingsStore
{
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
