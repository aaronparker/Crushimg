namespace ImageOptimizer.Core;

public enum MetadataPolicy
{
    Preserve,
    RemoveNonessential
}

public enum OptimizationPreset
{
    Lossless,
    HighQuality,
    SmallerFiles
}

public enum OptimizationStatus
{
    Optimized,
    NotSmaller,
    Unsupported,
    Unverifiable,
    Failed,
    Cancelled,
    ChangedExternally
}

public sealed record OptimizationResult(
    OptimizationStatus Status,
    long OriginalBytes,
    long ResultBytes,
    string Detail,
    string? OutputPath = null,
    RecycleEvidence? RecycleEvidence = null,
    bool AuxiliaryImageRemoved = false);

public sealed record OutputOptions(bool SaveAsNewFile, string FilenameTemplate, bool AutomaticallyRecycleOriginals = false,
    bool RemoveAuxiliaryImages = false)
{
    public const string DefaultTemplate = "{name}-optimized";
    public static OutputOptions Default { get; } = new(false, DefaultTemplate);

    public static bool IsValidTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template) ||
            template.IndexOf("{name}", StringComparison.Ordinal) < 0 ||
            template.IndexOf("{name}", StringComparison.Ordinal) != template.LastIndexOf("{name}", StringComparison.Ordinal))
        {
            return false;
        }

        string remaining = template.Replace("{name}", "", StringComparison.Ordinal);
        return remaining.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
               !remaining.Contains('{') && !remaining.Contains('}') &&
               !template.EndsWith(' ') && !template.EndsWith('.');
    }
}

public interface IImageOptimizationService
{
    Task<OptimizationResult> OptimizeAsync(
        string path,
        MetadataPolicy metadataPolicy,
        CancellationToken cancellationToken,
        OutputOptions? outputOptions = null,
        OptimizationPreset preset = OptimizationPreset.Lossless);
}
