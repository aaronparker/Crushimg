using ImageOptimizer.Core;
using Windows.Storage;

namespace ImageOptimizer.Services;

public sealed class SettingsStore : ISettingsStore
{
    private const string PolicyKey = "MetadataPolicy";
    private const string PresetKey = "OptimizationPreset";
    private const string OutputKey = "OutputOptions";
    private const string WindowPlacementKey = "WindowPlacement";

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

    public OptimizationPreset LoadPreset()
    {
        object? value = GetApplicationData().LocalSettings.Values[PresetKey];
        if (value is null)
        {
            return OptimizationPreset.Lossless;
        }

        if (value is string text && Enum.TryParse(text, out OptimizationPreset preset) && Enum.IsDefined(preset))
        {
            return preset;
        }

        throw new InvalidDataException(Strings.Get("InvalidPreset"));
    }

    public void SavePreset(OptimizationPreset preset)
    {
        if (!Enum.IsDefined(preset))
        {
            throw new ArgumentOutOfRangeException(nameof(preset));
        }

        GetApplicationData().LocalSettings.Values[PresetKey] = preset.ToString();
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
            object? recycle = composite.ContainsKey("AutomaticallyRecycleOriginals")
                ? composite["AutomaticallyRecycleOriginals"] : false;
            if (recycle is bool automaticallyRecycle)
            {
                return new OutputOptions(saveAsNew, template, automaticallyRecycle);
            }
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
            ["FilenameTemplate"] = options.FilenameTemplate,
            ["AutomaticallyRecycleOriginals"] = options.AutomaticallyRecycleOriginals
        };
        GetApplicationData().LocalSettings.Values[OutputKey] = composite;
    }

    public WindowPlacement? LoadWindowPlacement()
    {
        object? value = GetApplicationData().LocalSettings.Values[WindowPlacementKey];
        if (value is null)
        {
            return null;
        }

        if (value is ApplicationDataCompositeValue composite &&
            composite["X"] is int x && composite["Y"] is int y &&
            composite["Width"] is int width && composite["Height"] is int height &&
            composite["Maximized"] is bool maximized)
        {
            WindowPlacement placement = new(x, y, width, height, maximized);
            if (placement.IsValid)
            {
                return placement;
            }
        }

        throw new InvalidDataException(Strings.Get("InvalidWindowPlacement"));
    }

    public void SaveWindowPlacement(WindowPlacement placement)
    {
        if (!placement.IsValid)
        {
            throw new ArgumentException(Strings.Get("InvalidWindowPlacement"));
        }

        ApplicationDataCompositeValue composite = new()
        {
            ["X"] = placement.X,
            ["Y"] = placement.Y,
            ["Width"] = placement.Width,
            ["Height"] = placement.Height,
            ["Maximized"] = placement.Maximized
        };
        GetApplicationData().LocalSettings.Values[WindowPlacementKey] = composite;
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
