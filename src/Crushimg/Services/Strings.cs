using Microsoft.Windows.ApplicationModel.Resources;

namespace ImageOptimizer.Services;

public static class Strings
{
    private static readonly ResourceLoader Loader = new();

    public static string Get(string key) => Loader.GetString(key);
}
