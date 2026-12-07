namespace ImageOptimizer.Core;

internal static class ImageSizeLimits
{
    internal const int MaxBytes = 32 * 1024 * 1024;
    internal const long MaxPixels = 40_000_000;
    internal const long MaxAggregatePixels = 40_000_000;
}
