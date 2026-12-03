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
    public void LargeMixedSelectionIsPreserved()
    {
        string[] paths = Enumerable.Range(0, 40)
            .Select(index => $"C:\\Images with spaces\\image {index}.{(index % 2 == 0 ? "png" : "webp")}")
            .ToArray();
        string arguments = string.Join(" ", paths.Select(path => $"\"{path}\""));

        CollectionAssert.AreEqual(paths, ActivationFiles.FromLaunchArguments(arguments).ToArray());
    }

    [TestMethod]
    public void OrdinaryLaunchDoesNotSubmitTheExecutable()
    {
        Assert.IsEmpty(ActivationFiles.FromLaunchArguments(""));
        Assert.IsEmpty(ActivationFiles.FromLaunchArguments($"\"{Environment.ProcessPath}\""));
    }
}
