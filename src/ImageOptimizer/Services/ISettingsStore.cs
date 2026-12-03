using ImageOptimizer.Core;

namespace ImageOptimizer.Services;

public interface ISettingsStore
{
    MetadataPolicy Load();

    void Save(MetadataPolicy policy);

    OutputOptions LoadOutputOptions();

    void SaveOutputOptions(OutputOptions options);

    WindowPlacement? LoadWindowPlacement();

    void SaveWindowPlacement(WindowPlacement placement);
}
