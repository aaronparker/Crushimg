namespace ImageOptimizer.Core;

public enum MetadataPolicy
{
    Preserve,
    RemoveNonessential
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
    string Detail);

public interface IImageOptimizationService
{
    Task<OptimizationResult> OptimizeAsync(
        string path,
        MetadataPolicy metadataPolicy,
        CancellationToken cancellationToken);
}
