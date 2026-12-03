using ImageOptimizer.Core;

namespace ImageOptimizer.Services;

public interface ISettingsStore
{
    MetadataPolicy Load();

    void Save(MetadataPolicy policy);

    OptimizationPreset LoadPreset();

    void SavePreset(OptimizationPreset preset);

    OutputOptions LoadOutputOptions();

    void SaveOutputOptions(OutputOptions options);

    WindowPlacement? LoadWindowPlacement();

    void SaveWindowPlacement(WindowPlacement placement);
}
