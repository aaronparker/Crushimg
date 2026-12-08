using ImageOptimizer.Services;
using Windows.Graphics;

namespace ImageOptimizer.App.Tests;

[TestClass]
public sealed class WindowPlacementTests
{
    [TestMethod]
    public void VisiblePlacementIsPreserved()
    {
        WindowPlacement placement = new(-1700, 100, 800, 600, false);
        RectInt32 bounds = placement.FitToWorkArea(new RectInt32(-1920, 0, 1920, 1040));
        Assert.AreEqual(new RectInt32(-1700, 100, 800, 600), bounds);
    }

    [TestMethod]
    public void MissingMonitorAndOversizedWindowAreClamped()
    {
        WindowPlacement placement = new(int.MinValue, int.MaxValue, 4000, 3000, true);
        RectInt32 bounds = placement.FitToWorkArea(new RectInt32(0, 0, 1920, 1040));
        Assert.AreEqual(new RectInt32(0, 0, 1920, 1040), bounds);
    }

    [TestMethod]
    public void PlacementRequiresPositiveDimensions()
    {
        Assert.IsFalse(new WindowPlacement(0, 0, 0, 600, false).IsValid);
        Assert.IsFalse(new WindowPlacement(0, 0, 800, -1, false).IsValid);
    }
}
