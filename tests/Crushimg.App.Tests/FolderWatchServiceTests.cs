using System.Collections.Concurrent;
using System.Threading.Channels;
using ImageOptimizer.Services;

namespace ImageOptimizer.App.Tests;

[TestClass]
public sealed class FolderWatchServiceTests
{
    private string directory = null!;
    private FolderWatchService service = null!;
    private readonly Channel<WatchArrival> arrivals = Channel.CreateUnbounded<WatchArrival>();
    private readonly ConcurrentQueue<WatchArrival> accepted = new();

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), $"ImageTrim-watch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        service = new(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1));
        service.Arrived += arrival =>
        {
            accepted.Enqueue(arrival);
            arrivals.Writer.TryWrite(arrival);
        };
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await service.StopAsync();
        foreach (WatchArrival arrival in accepted)
        {
            await arrival.Readiness;
            arrival.Dispose();
        }
        Directory.Delete(directory, true);
    }

    private async Task<WatchArrival> NextAsync() =>
        await arrivals.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    [TestMethod]
    public async Task OnlyDirectNewImagesAndTemporaryRenamesAreAccepted()
    {
        string existing = Path.Combine(directory, "existing.jpg");
        File.WriteAllText(existing, "existing");
        string nested = Path.Combine(directory, "nested");
        Directory.CreateDirectory(nested);
        await service.ConfigureAsync(directory, true);

        File.AppendAllText(existing, "edited");
        File.Move(existing, Path.Combine(directory, "renamed.jpg"));
        File.WriteAllText(Path.Combine(nested, "child.png"), "nested");
        File.WriteAllText(Path.Combine(directory, "notes.txt"), "unsupported");
        string temporary = Path.Combine(directory, "download.partial");
        File.WriteAllText(temporary, "downloaded");
        File.Move(temporary, Path.Combine(directory, "download.JPG"));
        WatchArrival download = await NextAsync();
        Assert.AreEqual(Path.Combine(directory, "download.JPG"), download.Path);
        Assert.IsTrue(await download.Readiness);
        await Task.Delay(300);
        Assert.HasCount(1, accepted);

        File.Delete(download.Path);
        File.WriteAllText(download.Path, "genuinely new");
        WatchArrival replacement = await NextAsync();
        Assert.AreEqual(download.Path, replacement.Path);
        Assert.AreNotSame(download, replacement);
        Assert.IsTrue(await replacement.Readiness);
    }

    [TestMethod]
    public async Task LockedArrivalsWaitForTheWriterToFinish()
    {
        await service.ConfigureAsync(directory, true);
        string path = Path.Combine(directory, "slow.png");
        using (FileStream writer = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            writer.Write([1, 2, 3]);
            writer.Flush();
            WatchArrival arrival = await NextAsync();
            await Task.Delay(300);
            Assert.IsFalse(arrival.Readiness.IsCompleted);
            writer.Write([4, 5, 6]);
        }
        Assert.IsTrue(await accepted.Single().Readiness);
        Assert.HasCount(1, accepted);
    }

    [TestMethod]
    public async Task ReadinessTimeoutIsBoundedAndDoesNotStopLaterArrivals()
    {
        await service.StopAsync();
        service = new(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1));
        service.Arrived += arrival =>
        {
            accepted.Enqueue(arrival);
            arrivals.Writer.TryWrite(arrival);
        };
        await service.ConfigureAsync(directory, true);
        using (FileStream writer = new(Path.Combine(directory, "locked.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            writer.WriteByte(1);
            WatchArrival locked = await NextAsync();
            Assert.IsFalse(await locked.Readiness.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.IsFalse(locked.Token.IsCancellationRequested);
        }
        File.WriteAllText(Path.Combine(directory, "next.png"), "next");
        Assert.IsTrue(await (await NextAsync()).Readiness);
        Assert.AreEqual(FolderMonitoringState.Watching, service.GetStatus(directory)!.State);
    }

    [TestMethod]
    public async Task DisablingCancelsReadinessAndResumingDoesNotCatchUp()
    {
        await service.ConfigureAsync(directory, true);
        using FileStream writer = new(Path.Combine(directory, "pending.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        writer.WriteByte(1);
        WatchArrival pending = await NextAsync();
        await service.ConfigureAsync(directory, false);
        Assert.IsTrue(pending.Token.IsCancellationRequested);
        Assert.IsFalse(await pending.Readiness);
        File.WriteAllText(Path.Combine(directory, "missed.jpg"), "missed");
        await service.ConfigureAsync(directory, true);
        File.WriteAllText(Path.Combine(directory, "active.jpg"), "new");
        Assert.AreEqual(Path.Combine(directory, "active.jpg"), (await NextAsync()).Path);
        await Task.Delay(300);
        Assert.HasCount(2, accepted);
    }

    [TestMethod]
    public async Task LostEventsCancelPendingWorkAndRecoverWithoutCatchUp()
    {
        await service.ConfigureAsync(directory, true);
        using FileStream writer = new(Path.Combine(directory, "pending.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        WatchArrival pending = await NextAsync();
        service.ReportMonitoringFailure(directory, new InternalBufferOverflowException("Lost file events"));
        Assert.IsTrue(pending.Token.IsCancellationRequested);
        Assert.AreEqual(FolderMonitoringState.Error, service.GetStatus(directory)!.State);
        File.WriteAllText(Path.Combine(directory, "missed.jpg"), "missed during gap");
        await WaitUntilAsync(() => service.GetStatus(directory)?.State == FolderMonitoringState.Watching);
        StringAssert.Contains(service.GetStatus(directory)!.Detail, "Lost file events");
        File.WriteAllText(Path.Combine(directory, "after.jpg"), "after recovery");
        Assert.AreEqual(Path.Combine(directory, "after.jpg"), (await NextAsync()).Path);
        await Task.Delay(300);
        Assert.HasCount(2, accepted);
    }

    [TestMethod]
    public async Task MissingFolderRemainsConfiguredAndRecoversWithAFreshBaseline()
    {
        string missing = Path.Combine(directory, "missing");
        await service.ConfigureAsync(missing, true);
        Assert.AreEqual(FolderMonitoringState.Unavailable, service.GetStatus(missing)!.State);
        Directory.CreateDirectory(missing);
        File.WriteAllText(Path.Combine(missing, "already.jpg"), "baseline");
        await WaitUntilAsync(() => service.GetStatus(missing)?.State == FolderMonitoringState.Watching);
        File.WriteAllText(Path.Combine(missing, "new.jpg"), "arrival");
        Assert.AreEqual(Path.Combine(missing, "new.jpg"), (await NextAsync()).Path);
        await Task.Delay(300);
        Assert.HasCount(1, accepted);
    }

    [TestMethod]
    public async Task PublishedOutputsAreIgnoredButNewFilesReusingTheirPathsAreAccepted()
    {
        await service.ConfigureAsync(directory, true);
        string output = Path.Combine(directory, "generated.jpg");
        service.PublicationStarting(output);
        File.WriteAllText(output, "generated output");
        service.PublicationFinished(output, true);
        await Task.Delay(300);
        Assert.HasCount(0, accepted);
        Assert.IsTrue(service.IsGenerated(output));

        File.Delete(output);
        File.WriteAllText(output, "new user image");
        WatchArrival newImage = await NextAsync();
        Assert.AreEqual(output, newImage.Path);
        Assert.IsFalse(service.IsGenerated(output));
        Assert.IsTrue(await newImage.Readiness);
    }

    [TestMethod]
    public async Task FailedPublicationDoesNotSuppressFutureUserArrivals()
    {
        await service.ConfigureAsync(directory, true);
        string path = Path.Combine(directory, "not-published.png");
        service.PublicationStarting(path);
        service.PublicationFinished(path, false);
        File.WriteAllText(path, "user image");
        Assert.AreEqual(path, (await NextAsync()).Path);
    }

    [TestMethod]
    public async Task UserArrivalCollidingWithFailedPublicationIsNotLost()
    {
        await service.ConfigureAsync(directory, true);
        string path = Path.Combine(directory, "collision.png");
        service.PublicationStarting(path);
        File.WriteAllText(path, "user wins the filename race");
        string subsequent = Path.Combine(directory, "subsequent.jpg");
        File.WriteAllText(subsequent, "subsequent arrival");
        Assert.AreEqual(subsequent, (await NextAsync()).Path);
        Assert.HasCount(1, accepted);
        Assert.IsFalse(service.IsGenerated(path));
        service.PublicationFinished(path, false);
        Assert.AreEqual(path, (await NextAsync()).Path);
    }
}
