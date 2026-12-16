using System.Text.Json;
using System.Text.Json.Serialization;
using ImageOptimizer.Core;

namespace ImageOptimizer.Services;

public sealed class FileSettingsStore(string path, Func<string, string> text) : ISettingsStore
{
    public bool LoadMinimizeOnClose() => Read().MinimizeOnClose ?? false;

    public void SaveMinimizeOnClose(bool enabled)
    {
        FileSettings settings = Read();
        settings.MinimizeOnClose = enabled;
        Write(settings);
    }

    public bool LoadWatchOutputNoticeDismissed() => Read().WatchOutputNoticeDismissed ?? false;

    public void SaveWatchOutputNoticeDismissed(bool dismissed)
    {
        FileSettings settings = Read();
        settings.WatchOutputNoticeDismissed = dismissed;
        Write(settings);
    }

    public IReadOnlyList<WatchedFolderSettings> LoadWatchedFolders()
    {
        return ValidateWatchedFolders(Read().WatchedFolders, text);
    }

    public void SaveWatchedFolders(IReadOnlyList<WatchedFolderSettings> folders)
    {
        List<FileWatchedFolder> values = folders.Select(folder => new FileWatchedFolder
        {
            Path = folder.Path, IsEnabled = folder.IsEnabled
        }).ToList();
        ValidateWatchedFolders(values, text);
        FileSettings settings = Read();
        settings.WatchedFolders = values;
        Write(settings);
    }

    internal static IReadOnlyList<WatchedFolderSettings> ValidateWatchedFolders(
        List<FileWatchedFolder>? values, Func<string, string> text)
    {
        if (values is null)
        {
            return [];
        }

        List<WatchedFolderSettings> result = [];
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        foreach (FileWatchedFolder value in values)
        {
            if (value is null || string.IsNullOrWhiteSpace(value.Path) ||
                !Path.IsPathFullyQualified(value.Path) || value.IsEnabled is not bool enabled)
            {
                throw new InvalidDataException(text("InvalidWatchedFolders"));
            }

            string folderPath;
            try
            {
                folderPath = FolderWatchService.NormalizePath(value.Path);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new InvalidDataException(text("InvalidWatchedFolders"), exception);
            }

            if (!paths.Add(folderPath))
            {
                throw new InvalidDataException(text("InvalidWatchedFolders"));
            }
            result.Add(new(folderPath, enabled));
        }
        return result;
    }

    public AppTheme LoadAppTheme()
    {
        string? value = Read().AppTheme;
        if (value is null)
        {
            return AppTheme.System;
        }

        if (Enum.TryParse(value, out AppTheme theme) && Enum.IsDefined(theme))
        {
            return theme;
        }

        throw new InvalidDataException(text("InvalidTheme"));
    }

    public void SaveAppTheme(AppTheme theme)
    {
        if (!Enum.IsDefined(theme))
        {
            throw new ArgumentOutOfRangeException(nameof(theme));
        }

        FileSettings settings = Read();
        settings.AppTheme = theme.ToString();
        Write(settings);
    }

    public MetadataOptions LoadMetadataOptions()
    {
        FileSettings settings = Read();
        if (settings.MetadataOptions is not null)
        {
            if (settings.MetadataOptions.RemovePngMetadata is bool png &&
                settings.MetadataOptions.RemoveJpegMetadata is bool jpeg)
            {
                return new MetadataOptions(png, jpeg);
            }

            throw new InvalidDataException(text("InvalidSettings"));
        }

        string? value = settings.MetadataPolicy;
        if (value is null)
        {
            return MetadataOptions.Default;
        }

        if (Enum.TryParse(value, out MetadataPolicy policy) && Enum.IsDefined(policy))
        {
            bool remove = policy == MetadataPolicy.RemoveNonessential;
            return new MetadataOptions(remove, remove);
        }

        throw new InvalidDataException(text("InvalidSettings"));
    }

    public void SaveMetadataOptions(MetadataOptions options)
    {
        FileSettings settings = Read();
        settings.MetadataOptions = new FileMetadataOptions
        {
            RemovePngMetadata = options.RemovePngMetadata,
            RemoveJpegMetadata = options.RemoveJpegMetadata
        };
        Write(settings);
    }

    public OptimizationPreset LoadPreset()
    {
        string? value = Read().OptimizationPreset;
        if (value is null)
        {
            return OptimizationPreset.Lossless;
        }

        if (Enum.TryParse(value, out OptimizationPreset preset) && Enum.IsDefined(preset))
        {
            return preset;
        }

        throw new InvalidDataException(text("InvalidPreset"));
    }

    public void SavePreset(OptimizationPreset preset)
    {
        if (!Enum.IsDefined(preset))
        {
            throw new ArgumentOutOfRangeException(nameof(preset));
        }

        FileSettings settings = Read();
        settings.OptimizationPreset = preset.ToString();
        Write(settings);
    }

    public OutputOptions LoadOutputOptions()
    {
        FileOutputOptions? value = Read().OutputOptions;
        if (value is null)
        {
            return OutputOptions.Default;
        }

        if (value.SaveAsNewFile is bool saveAsNew && OutputOptions.IsValidTemplate(value.FilenameTemplate))
        {
            return new OutputOptions(saveAsNew, value.FilenameTemplate!, value.AutomaticallyRecycleOriginals ?? false,
                value.RemoveAuxiliaryImages ?? false);
        }

        throw new InvalidDataException(text("InvalidOutputSettings"));
    }

    public void SaveOutputOptions(OutputOptions options)
    {
        if (!OutputOptions.IsValidTemplate(options.FilenameTemplate))
        {
            throw new ArgumentException(text("InvalidTemplate"));
        }

        FileSettings settings = Read();
        settings.OutputOptions = new FileOutputOptions
        {
            SaveAsNewFile = options.SaveAsNewFile,
            FilenameTemplate = options.FilenameTemplate,
            AutomaticallyRecycleOriginals = options.AutomaticallyRecycleOriginals,
            RemoveAuxiliaryImages = options.RemoveAuxiliaryImages
        };
        Write(settings);
    }

    public WindowPlacement? LoadWindowPlacement()
    {
        FileWindowPlacement? value = Read().WindowPlacement;
        if (value is null)
        {
            return null;
        }

        if (value.X is int x && value.Y is int y && value.Width is int width &&
            value.Height is int height && value.Maximized is bool maximized)
        {
            WindowPlacement placement = new(x, y, width, height, maximized);
            if (placement.IsValid)
            {
                return placement;
            }
        }

        throw new InvalidDataException(text("InvalidWindowPlacement"));
    }

    public void SaveWindowPlacement(WindowPlacement placement)
    {
        if (!placement.IsValid)
        {
            throw new ArgumentException(text("InvalidWindowPlacement"));
        }

        FileSettings settings = Read();
        settings.WindowPlacement = new FileWindowPlacement
        {
            X = placement.X, Y = placement.Y, Width = placement.Width,
            Height = placement.Height, Maximized = placement.Maximized
        };
        Write(settings);
    }

    public ProcessPriority LoadProcessPriority()
    {
        string? value = Read().ProcessPriority;
        if (value is null)
        {
            return ProcessPriority.Normal;
        }

        if (Enum.TryParse(value, out ProcessPriority priority) && Enum.IsDefined(priority))
        {
            return priority;
        }

        throw new InvalidDataException(text("InvalidProcessPriority"));
    }

    public void SaveProcessPriority(ProcessPriority priority)
    {
        if (!Enum.IsDefined(priority))
        {
            throw new ArgumentOutOfRangeException(nameof(priority));
        }

        FileSettings settings = Read();
        settings.ProcessPriority = priority.ToString();
        Write(settings);
    }

    private FileSettings Read()
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, FileSettingsJsonContext.Default.FileSettings)
                ?? throw new InvalidDataException(text("InvalidSettings"));
        }
        catch (FileNotFoundException)
        {
            return new FileSettings();
        }
        catch (DirectoryNotFoundException)
        {
            return new FileSettings();
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(text("InvalidSettings"), exception);
        }
    }

    private void Write(FileSettings settings)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = new(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, FileSettingsJsonContext.Default.FileSettings);
            }
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}

internal sealed class FileSettings
{
    public bool? MinimizeOnClose { get; set; }
    public bool? WatchOutputNoticeDismissed { get; set; }
    public List<FileWatchedFolder>? WatchedFolders { get; set; }
    public string? AppTheme { get; set; }
    public string? ProcessPriority { get; set; }
    public string? MetadataPolicy { get; set; }
    public FileMetadataOptions? MetadataOptions { get; set; }
    public string? OptimizationPreset { get; set; }
    public FileOutputOptions? OutputOptions { get; set; }
    public FileWindowPlacement? WindowPlacement { get; set; }
}

internal sealed class FileWatchedFolder
{
    public string? Path { get; set; }
    public bool? IsEnabled { get; set; }
}

internal sealed class FileMetadataOptions
{
    public bool? RemovePngMetadata { get; set; }
    public bool? RemoveJpegMetadata { get; set; }
}

internal sealed class FileOutputOptions
{
    public bool? SaveAsNewFile { get; set; }
    public string? FilenameTemplate { get; set; }
    public bool? AutomaticallyRecycleOriginals { get; set; }
    public bool? RemoveAuxiliaryImages { get; set; }
}

internal sealed class FileWindowPlacement
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public bool? Maximized { get; set; }
}

[JsonSerializable(typeof(FileSettings))]
internal sealed partial class FileSettingsJsonContext : JsonSerializerContext;
