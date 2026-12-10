using ImageOptimizer.Core;
using System.Text.Json;
using Windows.Storage;

namespace ImageOptimizer.Services;

public sealed class SettingsStore : ISettingsStore
{
    private const string AppThemeKey = "AppTheme";
    private const string PolicyKey = "MetadataPolicy";
    private const string MetadataOptionsKey = "MetadataOptions";
    private const string PresetKey = "OptimizationPreset";
    private const string OutputKey = "OutputOptions";
    private const string WindowPlacementKey = "WindowPlacement";
    private const string ProcessPriorityKey = "ProcessPriority";
    private const string WatchedFoldersKey = "WatchedFolders";
    private const string WatchOutputNoticeDismissedKey = "WatchOutputNoticeDismissed";
    private const string MinimizeOnCloseKey = "MinimizeOnClose";

    public bool LoadMinimizeOnClose()
    {
        object? value = GetApplicationData().LocalSettings.Values[MinimizeOnCloseKey];
        return value switch
        {
            null => false,
            bool enabled => enabled,
            _ => throw new InvalidDataException(Strings.Get("InvalidMinimizeOnClose"))
        };
    }

    public void SaveMinimizeOnClose(bool enabled) =>
        GetApplicationData().LocalSettings.Values[MinimizeOnCloseKey] = enabled;

    public bool LoadWatchOutputNoticeDismissed()
    {
        object? value = GetApplicationData().LocalSettings.Values[WatchOutputNoticeDismissedKey];
        return value switch
        {
            null => false,
            bool dismissed => dismissed,
            _ => throw new InvalidDataException(Strings.Get("InvalidSettings"))
        };
    }

    public void SaveWatchOutputNoticeDismissed(bool dismissed) =>
        GetApplicationData().LocalSettings.Values[WatchOutputNoticeDismissedKey] = dismissed;

    public IReadOnlyList<WatchedFolderSettings> LoadWatchedFolders()
    {
        object? value = GetApplicationData().LocalSettings.Values[WatchedFoldersKey];
        if (value is null)
        {
            return [];
        }
        if (value is not string json)
        {
            throw new InvalidDataException(Strings.Get("InvalidWatchedFolders"));
        }
        try
        {
            FileSettings settings = JsonSerializer.Deserialize(json, FileSettingsJsonContext.Default.FileSettings)
                ?? throw new InvalidDataException(Strings.Get("InvalidWatchedFolders"));
            return FileSettingsStore.ValidateWatchedFolders(settings.WatchedFolders, Strings.Get);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(Strings.Get("InvalidWatchedFolders"), exception);
        }
    }

    public void SaveWatchedFolders(IReadOnlyList<WatchedFolderSettings> folders)
    {
        FileSettings settings = new()
        {
            WatchedFolders = folders.Select(folder => new FileWatchedFolder
            {
                Path = folder.Path, IsEnabled = folder.IsEnabled
            }).ToList()
        };
        FileSettingsStore.ValidateWatchedFolders(settings.WatchedFolders, Strings.Get);
        string json = JsonSerializer.Serialize(settings, FileSettingsJsonContext.Default.FileSettings);
        // Store each complete configuration in one value; never partially update folder toggles.
        GetApplicationData().LocalSettings.Values[WatchedFoldersKey] = json;
    }

    public AppTheme LoadAppTheme()
    {
        object? value = GetApplicationData().LocalSettings.Values[AppThemeKey];
        if (value is null)
        {
            return AppTheme.System;
        }

        if (value is string text && Enum.TryParse(text, out AppTheme theme) && Enum.IsDefined(theme))
        {
            return theme;
        }

        throw new InvalidDataException(Strings.Get("InvalidTheme"));
    }

    public void SaveAppTheme(AppTheme theme)
    {
        if (!Enum.IsDefined(theme))
        {
            throw new ArgumentOutOfRangeException(nameof(theme));
        }

        GetApplicationData().LocalSettings.Values[AppThemeKey] = theme.ToString();
    }

    public MetadataOptions LoadMetadataOptions()
    {
        var values = GetApplicationData().LocalSettings.Values;
        object? options = values[MetadataOptionsKey];
        if (options is not null)
        {
            if (options is ApplicationDataCompositeValue composite &&
                composite.TryGetValue("RemovePngMetadata", out object? png) && png is bool removePng &&
                composite.TryGetValue("RemoveJpegMetadata", out object? jpeg) && jpeg is bool removeJpeg)
            {
                return new MetadataOptions(removePng, removeJpeg);
            }

            throw new InvalidDataException(Strings.Get("InvalidSettings"));
        }

        object? value = values[PolicyKey];
        if (value is null)
        {
            return MetadataOptions.Default;
        }

        if (value is string text && Enum.TryParse(text, out MetadataPolicy policy) && Enum.IsDefined(policy))
        {
            bool remove = policy == MetadataPolicy.RemoveNonessential;
            return new MetadataOptions(remove, remove);
        }

        throw new InvalidDataException(Strings.Get("InvalidSettings"));
    }

    public void SaveMetadataOptions(MetadataOptions options)
    {
        ApplicationDataCompositeValue composite = new()
        {
            ["RemovePngMetadata"] = options.RemovePngMetadata,
            ["RemoveJpegMetadata"] = options.RemoveJpegMetadata
        };
        GetApplicationData().LocalSettings.Values[MetadataOptionsKey] = composite;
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
            object? removeAuxiliary = composite.ContainsKey("RemoveAuxiliaryImages")
                ? composite["RemoveAuxiliaryImages"] : false;
            if (recycle is bool automaticallyRecycle && removeAuxiliary is bool removeAuxiliaryImages)
            {
                return new OutputOptions(saveAsNew, template, automaticallyRecycle, removeAuxiliaryImages);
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
            ["AutomaticallyRecycleOriginals"] = options.AutomaticallyRecycleOriginals,
            ["RemoveAuxiliaryImages"] = options.RemoveAuxiliaryImages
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

    public ProcessPriority LoadProcessPriority()
    {
        object? value = GetApplicationData().LocalSettings.Values[ProcessPriorityKey];
        if (value is null)
        {
            return ProcessPriority.Normal;
        }

        if (value is string text && Enum.TryParse(text, out ProcessPriority priority) && Enum.IsDefined(priority))
        {
            return priority;
        }

        throw new InvalidDataException(Strings.Get("InvalidProcessPriority"));
    }

    public void SaveProcessPriority(ProcessPriority priority)
    {
        if (!Enum.IsDefined(priority))
        {
            throw new ArgumentOutOfRangeException(nameof(priority));
        }

        GetApplicationData().LocalSettings.Values[ProcessPriorityKey] = priority.ToString();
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
