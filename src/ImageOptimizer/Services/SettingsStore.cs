using ImageOptimizer.Core;
using Windows.Storage;

namespace ImageOptimizer.Services;

public sealed class SettingsStore : ISettingsStore
{
    private const string PolicyKey = "MetadataPolicy";

    public MetadataPolicy Load()
    {
        object? value = GetApplicationData().LocalSettings.Values[PolicyKey];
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
        GetApplicationData().LocalSettings.Values[PolicyKey] = policy.ToString();
    }

    private static ApplicationData GetApplicationData()
    {
        try
        {
            return ApplicationData.Current;
        }
        catch (InvalidOperationException exception) when (exception.HResult == unchecked((int)0x80073D54))
        {
            throw new InvalidOperationException(Strings.Get("PackageIdentityRequired"), exception);
        }
    }
}
