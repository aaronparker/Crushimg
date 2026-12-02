using CommunityToolkit.Mvvm.ComponentModel;
using ImageOptimizer.Core;

namespace ImageOptimizer.ViewModels;

public sealed partial class Submission : ObservableObject
{
    public Submission(string path, MetadataPolicy metadataPolicy, Func<string, string> text)
    {
        Path = path;
        MetadataPolicy = metadataPolicy;
        Status = text("Queued");
    }

    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public MetadataPolicy MetadataPolicy { get; }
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
