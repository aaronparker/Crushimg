using ImageOptimizer.Core;
using Windows.Storage;

namespace ImageOptimizer.Services;

public sealed class SettingsStore : ISettingsStore
{
    private const string PolicyKey = "MetadataPolicy";

    public MetadataPolicy Load()
    {
        object? value = ApplicationData.Current.LocalSettings.Values[PolicyKey];
        if (value is null)
        {
            return MetadataPolicy.Preserve;
        }

        if (value is string text && Enum.TryParse(text, out MetadataPolicy policy) && Enum.IsDefined(policy))
        {
            return policy;
        }

        throw new InvalidDataException(Strings.Get("InvalidSettings"));
    }

    public void Save(MetadataPolicy policy)
    {
        ApplicationData.Current.LocalSettings.Values[PolicyKey] = policy.ToString();
    }
}
