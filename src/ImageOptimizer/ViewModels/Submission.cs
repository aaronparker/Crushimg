using CommunityToolkit.Mvvm.ComponentModel;
using ImageOptimizer.Core;
using ImageOptimizer.Services;

namespace ImageOptimizer.ViewModels;

public sealed partial class Submission : ObservableObject
{
    public Submission(string path, MetadataPolicy metadataPolicy, Func<string, string> text, OutputOptions? outputOptions = null,
        OptimizationPreset preset = OptimizationPreset.Lossless)
    {
        Path = path;
        MetadataPolicy = metadataPolicy;
        OutputOptions = outputOptions ?? OutputOptions.Default;
        Preset = preset;
        Status = text("Queued");
    }

    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string IconPath => System.IO.Path.GetExtension(Path).ToLowerInvariant() switch
    {
        ".png" or ".apng" => "ms-appx:///Assets/png.png",
        ".jpg" or ".jpeg" or ".mpo" => "ms-appx:///Assets/jpeg.png",
        _ => "ms-appx:///Assets/image.png"
    };
    public MetadataPolicy MetadataPolicy { get; private set; }
    public OutputOptions OutputOptions { get; private set; }
    public OptimizationPreset Preset { get; private set; }
    public string ResultPath => OutputPath ?? Path;
    public RecycleEvidence? RecycleEvidence { get; set; }
    public bool OriginalRecycled { get; set; }
    internal WatchArrival? WatchArrival { get; set; }
    internal string? WatchFolderPath { get; set; }
    internal bool IsProcessing { get; set; }

    public void PrepareForRetry(MetadataPolicy metadataPolicy, OutputOptions outputOptions,
        OptimizationPreset preset, Func<string, string> text)
    {
        MetadataPolicy = metadataPolicy;
        OutputOptions = outputOptions;
        Preset = preset;
        Status = text("Queued");
        Detail = "";
        OriginalSize = "-";
        ResultSize = "-";
        Savings = "-";
        OutputPath = null;
        RecycleEvidence = null;
        IsCompleted = false;
        WatchFolderPath = null;
        IsProcessing = false;
    }

    [ObservableProperty]
    public partial string? OutputPath { get; set; }
    public override string ToString() => Name;

    [ObservableProperty]
    public partial string Status { get; set; }

    [ObservableProperty]
    public partial string Detail { get; set; } = "";

    [ObservableProperty]
    public partial string OriginalSize { get; set; } = "-";

    [ObservableProperty]
    public partial string ResultSize { get; set; } = "-";

    [ObservableProperty]
    public partial string Savings { get; set; } = "-";

    [ObservableProperty]
    public partial bool IsCompleted { get; set; }
}
