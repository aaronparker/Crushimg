using ImageOptimizer.Core;

namespace ImageOptimizer.Services;

public interface ISettingsStore
{
    MetadataPolicy Load();

    void Save(MetadataPolicy policy);
}
