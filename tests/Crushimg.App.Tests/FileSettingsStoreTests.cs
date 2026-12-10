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
        directory = Path.Combine(Path.GetTempPath(), $"Crushimg-settings-{Guid.NewGuid():N}");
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
        Assert.AreEqual(MetadataOptions.Default, store.LoadMetadataOptions());
        Assert.AreEqual(OptimizationPreset.Lossless, store.LoadPreset());
        Assert.AreEqual(OutputOptions.Default, store.LoadOutputOptions());
        Assert.IsNull(store.LoadWindowPlacement());
        Assert.AreEqual(AppTheme.System, store.LoadAppTheme());
        Assert.AreEqual(ProcessPriority.Normal, store.LoadProcessPriority());
        Assert.IsFalse(store.LoadWatchOutputNoticeDismissed());
        Assert.IsFalse(store.LoadMinimizeOnClose());

        store.SaveWatchOutputNoticeDismissed(true);
        store.SaveMinimizeOnClose(true);
        store.SaveAppTheme(AppTheme.Dark);
        store.SaveMetadataOptions(new MetadataOptions(true, false));
        store.SavePreset(OptimizationPreset.HighQuality);
        store.SaveOutputOptions(new OutputOptions(true, "{name}-new", true, true));
        store.SaveWindowPlacement(new WindowPlacement(-100, 25, 800, 600, true));
        store.SaveProcessPriority(ProcessPriority.Low);

        FileSettingsStore reopened = new(path, key => key);
        Assert.AreEqual(new MetadataOptions(true, false), reopened.LoadMetadataOptions());
        Assert.AreEqual(OptimizationPreset.HighQuality, reopened.LoadPreset());
        Assert.AreEqual(new OutputOptions(true, "{name}-new", true, true), reopened.LoadOutputOptions());
        Assert.AreEqual(new WindowPlacement(-100, 25, 800, 600, true), reopened.LoadWindowPlacement());
        Assert.AreEqual(AppTheme.Dark, reopened.LoadAppTheme());
        Assert.AreEqual(ProcessPriority.Low, reopened.LoadProcessPriority());
        Assert.IsTrue(reopened.LoadWatchOutputNoticeDismissed());
        Assert.IsTrue(reopened.LoadMinimizeOnClose());

        reopened.SaveMinimizeOnClose(false);
        Assert.IsFalse(store.LoadMinimizeOnClose());
        Assert.AreEqual(AppTheme.Dark, store.LoadAppTheme());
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
    public void WatchedFoldersRoundTripWithoutChangingOtherSettings()
    {
        FileSettingsStore store = new(path, key => key);
        Assert.HasCount(0, store.LoadWatchedFolders());
        store.SaveOutputOptions(new(true, "{name}-small", true));
        WatchedFolderSettings[] folders =
        [
            new(Path.Combine(directory, "first"), true),
            new(Path.Combine(directory, "second"), false)
        ];
        store.SaveWatchedFolders(folders);
        FileSettingsStore reopened = new(path, key => key);
        CollectionAssert.AreEqual(folders, reopened.LoadWatchedFolders().ToArray());
        Assert.AreEqual(new OutputOptions(true, "{name}-small", true), reopened.LoadOutputOptions());
        reopened.SaveAppTheme(AppTheme.Dark);
        CollectionAssert.AreEqual(folders, store.LoadWatchedFolders().ToArray());
        reopened.SaveWatchedFolders([]);
        Assert.HasCount(0, store.LoadWatchedFolders());
    }

    [TestMethod]
    [DataRow("{\"WatchedFolders\":[{\"Path\":\"relative\",\"IsEnabled\":true}]}")]
    [DataRow("{\"WatchedFolders\":[{\"Path\":\"C:\\\\photos\"}]}")]
    [DataRow("{\"WatchedFolders\":[null]}")]
    [DataRow("{\"WatchedFolders\":[{\"Path\":\"C:\\\\photos\",\"IsEnabled\":true},{\"Path\":\"c:\\\\photos\\\\\",\"IsEnabled\":false}]}")]
    public void InvalidWatchedFoldersAreReported(string json)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, json);
        FileSettingsStore store = new(path, key => key);
        Assert.ThrowsExactly<InvalidDataException>(() => store.LoadWatchedFolders());
        Assert.AreEqual(json, File.ReadAllText(path));
    }

    [TestMethod]
    [DataRow("RemoveNonessential", true)]
    [DataRow("Preserve", false)]
    public void PreviousMetadataPolicyMigratesToBothFormats(string policy, bool remove)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, $"{{\"MetadataPolicy\":\"{policy}\"}}");
        FileSettingsStore store = new(path, key => key);
        Assert.AreEqual(new MetadataOptions(remove, remove), store.LoadMetadataOptions());

        store.SaveMetadataOptions(new MetadataOptions(!remove, remove));
        Assert.AreEqual(new MetadataOptions(!remove, remove), new FileSettingsStore(path, key => key).LoadMetadataOptions());
    }

    [TestMethod]
    public void InvalidPerFormatMetadataSettingsAreReported()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "{\"MetadataPolicy\":\"Preserve\",\"MetadataOptions\":{\"RemovePngMetadata\":true}}");
        FileSettingsStore store = new(path, key => key);
        Assert.ThrowsExactly<InvalidDataException>(() => store.LoadMetadataOptions());
    }

    [TestMethod]
    public void InvalidDataIsReportedAndNotOverwritten()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "{\"OutputOptions\":{\"SaveAsNewFile\":false,\"FilenameTemplate\":\"invalid\"}}");
        FileSettingsStore store = new(path, key => key);
        Assert.ThrowsExactly<InvalidDataException>(() => store.LoadOutputOptions());
        File.WriteAllText(path, "{");
        Assert.ThrowsExactly<InvalidDataException>(() => store.LoadMetadataOptions());
        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveMetadataOptions(MetadataOptions.Default));
        Assert.AreEqual("{", File.ReadAllText(path));
    }
}
