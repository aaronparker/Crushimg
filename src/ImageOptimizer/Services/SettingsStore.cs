using ImageOptimizer.Core;
using Windows.Storage;

namespace ImageOptimizer.Services;

public sealed class SettingsStore : ISettingsStore
{
    private const string PolicyKey = "MetadataPolicy";
    private const string OutputKey = "OutputOptions";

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

    public OutputOptions LoadOutputOptions()
    {
        object? value = GetApplicationData().LocalSettings.Values[OutputKey];
        if (value is null)
        {
            return OutputOptions.Default;
        }

        if (value is ApplicationDataCompositeValue composite &&
            composite["SaveAsNewFile"] is bool saveAsNew &&
            composite["FilenameTemplate"] is string template &&
            OutputOptions.IsValidTemplate(template))
        {
            return new OutputOptions(saveAsNew, template);
        }

        throw new InvalidDataException(Strings.Get("InvalidOutputSettings"));
    }

    public void SaveOutputOptions(OutputOptions options)
    {
        if (!OutputOptions.IsValidTemplate(options.FilenameTemplate))
        {
            throw new ArgumentException(Strings.Get("InvalidTemplate"));
        }

        ApplicationDataCompositeValue composite = new()
        {
            ["SaveAsNewFile"] = options.SaveAsNewFile,
            ["FilenameTemplate"] = options.FilenameTemplate
        };
        GetApplicationData().LocalSettings.Values[OutputKey] = composite;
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
