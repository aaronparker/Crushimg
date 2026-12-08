namespace ImageOptimizer.Core;

public interface IImagePublicationObserver
{
    void PublicationStarting(string path);
    void PublicationFinished(string path, bool published);
}
