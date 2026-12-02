using ImageOptimizer.Services;

namespace ImageOptimizer.App.Tests;

[TestClass]
public sealed class ActivationFilesTests
{
    [TestMethod]
    public void QuotedPathsAndMultipleFilesArePreserved()
    {
        string[] paths = ActivationFiles.FromLaunchArguments(
            "\"C:\\Images with spaces\\one.png\" \"C:\\Images\\two.webp\"").ToArray();
        CollectionAssert.AreEqual(new[] { "C:\\Images with spaces\\one.png", "C:\\Images\\two.webp" }, paths);
    }

    [TestMethod]
    public void OrdinaryLaunchDoesNotSubmitTheExecutable()
    {
        Assert.IsEmpty(ActivationFiles.FromLaunchArguments(""));
        Assert.IsEmpty(ActivationFiles.FromLaunchArguments($"\"{Environment.ProcessPath}\""));
    }
}
