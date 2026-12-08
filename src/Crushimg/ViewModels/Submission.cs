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
    public string IconPath => ResultStatus == OptimizationStatus.Failed
        ? "ms-appx:///Assets/fileicons/broken.png"
        : System.IO.Path.GetExtension(Path).ToLowerInvariant() switch
    {
        ".7z" => "ms-appx:///Assets/fileicons/7z.png",
        ".apng" => "ms-appx:///Assets/fileicons/apng.png",
        ".dng" => "ms-appx:///Assets/fileicons/dng.png",
        ".heic" or ".heif" => "ms-appx:///Assets/fileicons/heic.png",
        ".jpg" or ".jpeg" or ".jfif" or ".mpo" => "ms-appx:///Assets/fileicons/jpeg.png",
        ".png" => "ms-appx:///Assets/fileicons/png.png",
        ".raw" or ".3fr" or ".ari" or ".arw" or ".bay" or ".cap" or ".cr2" or ".cr3" or
        ".dcs" or ".dcr" or ".drf" or ".eip" or ".erf" or ".fff" or ".gpr" or ".iiq" or
        ".k25" or ".kdc" or ".mdc" or ".mef" or ".mos" or ".mrw" or ".nef" or ".nrw" or
        ".obm" or ".orf" or ".pef" or ".ptx" or ".rwl" or ".rw2" or ".rwz" or ".srf" or
        ".sr2" or ".x3f" => "ms-appx:///Assets/fileicons/raw.png",
        ".webp" => "ms-appx:///Assets/fileicons/image.png",
        ".zip" => "ms-appx:///Assets/fileicons/zip.png",
        _ => "ms-appx:///Assets/fileicons/file.png"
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
        ResultStatus = null;
        RecycleEvidence = null;
        IsCompleted = false;
        WatchFolderPath = null;
        IsProcessing = false;
    }

    [ObservableProperty]
    public partial string? OutputPath { get; set; }

    [ObservableProperty]
    public partial OptimizationStatus? ResultStatus { get; set; }

    partial void OnResultStatusChanged(OptimizationStatus? value) => OnPropertyChanged(nameof(IconPath));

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
