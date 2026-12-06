using ImageOptimizer.Core;
using ImageOptimizer.Services;

namespace ImageOptimizer.App.Tests;

[TestClass]
public sealed class FileSettingsStoreTests
{
    private string directory = null!;
    private string path = null!;

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), $"ImageTrim-settings-{Guid.NewGuid():N}");
        path = Path.Combine(directory, "settings.json");
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    [TestMethod]
    public void DefaultsAndChangesPersistAcrossInstances()
    {
        FileSettingsStore store = new(path, key => key);
        Assert.AreEqual(MetadataPolicy.Preserve, store.Load());
        Assert.AreEqual(OptimizationPreset.Lossless, store.LoadPreset());
        Assert.AreEqual(OutputOptions.Default, store.LoadOutputOptions());
        Assert.IsNull(store.LoadWindowPlacement());

        store.Save(MetadataPolicy.RemoveNonessential);
        store.SavePreset(OptimizationPreset.HighQuality);
        store.SaveOutputOptions(new OutputOptions(true, "{name}-new", true));
        store.SaveWindowPlacement(new WindowPlacement(-100, 25, 800, 600, true));

        FileSettingsStore reopened = new(path, key => key);
        Assert.AreEqual(MetadataPolicy.RemoveNonessential, reopened.Load());
        Assert.AreEqual(OptimizationPreset.HighQuality, reopened.LoadPreset());
        Assert.AreEqual(new OutputOptions(true, "{name}-new", true), reopened.LoadOutputOptions());
        Assert.AreEqual(new WindowPlacement(-100, 25, 800, 600, true), reopened.LoadWindowPlacement());
    }

    [TestMethod]
    public void PreviousOutputSettingsDefaultToKeepingOriginals()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "{\"OutputOptions\":{\"SaveAsNewFile\":true,\"FilenameTemplate\":\"{name}-new\"}}");
        FileSettingsStore store = new(path, key => key);
        Assert.AreEqual(new OutputOptions(true, "{name}-new", false), store.LoadOutputOptions());
    }

    [TestMethod]
    public void InvalidDataIsReportedAndNotOverwritten()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "{\"OutputOptions\":{\"SaveAsNewFile\":false,\"FilenameTemplate\":\"invalid\"}}");
        FileSettingsStore store = new(path, key => key);
        Assert.ThrowsExactly<InvalidDataException>(() => store.LoadOutputOptions());
        File.WriteAllText(path, "{");
        Assert.ThrowsExactly<InvalidDataException>(() => store.Load());
        Assert.ThrowsExactly<InvalidDataException>(() => store.Save(MetadataPolicy.Preserve));
        Assert.AreEqual("{", File.ReadAllText(path));
    }
}
