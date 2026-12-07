using System.ComponentModel;
using System.Diagnostics;
using ImageOptimizer.Core;

namespace ImageOptimizer.Services;

public enum FolderMonitoringState
{
    Watching,
    Disabled,
    Unavailable,
    Error
}

public sealed record FolderMonitoringStatus(FolderMonitoringState State, string Detail);

public sealed class WatchArrival : IDisposable
{
    private readonly CancellationTokenSource cancellation;
    private bool disposed;
    public string Path { get; }
    public string FolderPath { get; }
    public CancellationToken Token { get; }
    public Task<bool> Readiness { get; internal set; } = Task.FromResult(true);

    internal WatchArrival(string path, string folderPath, CancellationToken folderToken)
    {
        Path = path;
        FolderPath = folderPath;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(folderToken);
        Token = cancellation.Token;
    }

    internal void Cancel()
    {
        lock (cancellation)
        {
            if (!disposed)
            {
                cancellation.Cancel();
            }
        }
    }

    public void Dispose()
    {
        lock (cancellation)
        {
            if (!disposed)
            {
                cancellation.Cancel();
                cancellation.Dispose();
                disposed = true;
            }
        }
    }
}

public sealed class FolderWatchService : IImagePublicationObserver, IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, FolderSession> folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> publishing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<FolderSession>> publicationArrivals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageFileIdentity> generated = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource shutdown = new();
    private readonly TimeSpan readinessTimeout;
    private readonly TimeSpan settlingTime;
    private readonly TimeSpan recoveryInterval;
    private readonly Task recovery;
    private bool disposed;

    public event Action<WatchArrival>? Arrived;
    public event Action<string>? StatusChanged;

    public FolderWatchService() : this(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5))
    {
    }

    internal FolderWatchService(TimeSpan readinessTimeout, TimeSpan settlingTime, TimeSpan recoveryInterval)
    {
        this.readinessTimeout = readinessTimeout;
        this.settlingTime = settlingTime;
        this.recoveryInterval = recoveryInterval;
        recovery = Task.Run(RecoverAsync);
    }

    public static string NormalizePath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            path = @"\\" + path[8..];
        }
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            path = path[4..];
        }
        string fullPath = System.IO.Path.GetFullPath(path);
        return System.IO.Path.TrimEndingDirectorySeparator(fullPath);
    }

    public static bool IsSupported(string path) => System.IO.Path.GetExtension(path).ToUpperInvariant() is
        ".PNG" or ".APNG" or ".JPG" or ".JPEG" or ".MPO" or ".WEBP";

    public static Task ValidateFolderAsync(string path) => Task.Run(() =>
    {
        // Enumerate rather than using Directory.Exists, which hides access failures.
        using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
        entries.MoveNext();
    });

    public Task ConfigureAsync(string path, bool enabled)
    {
        path = NormalizePath(path);
        FolderSession session;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (folders.Remove(path, out FolderSession? previous))
            {
                previous.Dispose();
            }
            session = new(path, enabled);
            folders.Add(path, session);
            StatusChanged?.Invoke(path);
        }
        return enabled ? StartAsync(session) : Task.CompletedTask;
    }

    public void Remove(string path)
    {
        lock (gate)
        {
            if (folders.Remove(path, out FolderSession? session))
            {
                session.Dispose();
            }
        }
    }

    public FolderMonitoringStatus? GetStatus(string path)
    {
        lock (gate)
        {
            return folders.TryGetValue(path, out FolderSession? session) ? session.Status : null;
        }
    }

    private Task StartAsync(FolderSession session)
    {
        CancellationToken generation;
        lock (gate)
        {
            if (!IsCurrent(session) || session.Starting || !session.Enabled)
            {
                return Task.CompletedTask;
            }
            session.Starting = true;
            generation = session.Cancellation.Token;
        }
        return Task.Run(() =>
        {
            FileSystemWatcher? watcher = null;
            try
            {
                HashSet<string> existing = Directory.EnumerateFiles(session.Path)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                watcher = new(session.Path)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    InternalBufferSize = 32 * 1024
                };
                FileSystemWatcher source = watcher;
                watcher.Created += (_, args) => OnCreated(session, source, args.FullPath);
                watcher.Deleted += (_, args) => OnDeleted(session, source, args.FullPath);
                watcher.Renamed += (_, args) => OnRenamed(session, source, args.OldFullPath, args.FullPath);
                watcher.Error += (_, args) => FailSession(session, source, args.GetException());
                lock (gate)
                {
                    if (!IsCurrent(session) || generation.IsCancellationRequested)
                    {
                        return;
                    }
                    session.Known = existing;
                    session.Watcher = watcher;
                    watcher.EnableRaisingEvents = true;
                    watcher = null;
                    session.Status = new(FolderMonitoringState.Watching, session.Status.Detail);
                    StatusChanged?.Invoke(session.Path);
                }
            }
            catch (Exception exception) when (IsMonitoringFailure(exception))
            {
                lock (gate)
                {
                    if (IsCurrent(session) && !generation.IsCancellationRequested)
                    {
                        FailSession(session, null, exception);
                    }
                }
            }
            finally
            {
                watcher?.Dispose();
                lock (gate)
                {
                    if (IsCurrent(session) && !generation.IsCancellationRequested)
                    {
                        session.Starting = false;
                    }
                }
            }
        });
    }

    private bool IsCurrent(FolderSession session) =>
        !disposed && folders.TryGetValue(session.Path, out FolderSession? current) && ReferenceEquals(session, current);

    private bool IsActive(FolderSession session, FileSystemWatcher source) =>
        IsCurrent(session) && ReferenceEquals(session.Watcher, source) && session.Enabled;

    private void OnCreated(FolderSession session, FileSystemWatcher source, string path)
    {
        lock (gate)
        {
            if (IsActive(session, source) && session.Known.Add(path))
            {
                AcceptArrival(session, path);
            }
        }
    }

    private void OnDeleted(FolderSession session, FileSystemWatcher source, string path)
    {
        lock (gate)
        {
            if (!IsActive(session, source))
            {
                return;
            }
            session.Known.Remove(path);
            if (session.Arrivals.Remove(path, out WatchArrival? arrival))
            {
                arrival.Cancel();
            }
            // Retain generated identities: delayed delete events must not reclassify our replacement.
        }
    }

    private void OnRenamed(FolderSession session, FileSystemWatcher source, string oldPath, string path)
    {
        lock (gate)
        {
            if (!IsActive(session, source))
            {
                return;
            }
            session.Known.Remove(oldPath);
            if (session.Arrivals.Remove(oldPath, out WatchArrival? arrival))
            {
                arrival.Cancel();
            }
            if (generated.Remove(oldPath, out ImageFileIdentity identity))
            {
                generated[path] = identity;
            }
            bool added = session.Known.Add(path);
            if (added && !IsSupported(oldPath))
            {
                AcceptArrival(session, path);
            }
        }
    }

    private void AcceptArrival(FolderSession session, string path)
    {
        if (!IsSupported(path) || Directory.Exists(path))
        {
            return;
        }
        if (publishing.Contains(path))
        {
            if (!publicationArrivals.TryGetValue(path, out HashSet<FolderSession>? waiting))
            {
                waiting = [];
                publicationArrivals.Add(path, waiting);
            }
            waiting.Add(session);
            return;
        }
        if (IsGeneratedLocked(path))
        {
            return;
        }
        WatchArrival arrival = new(path, session.Path, session.Cancellation.Token);
        session.Arrivals[path] = arrival;
        Stopwatch elapsed = Stopwatch.StartNew();
        arrival.Readiness = Task.Run(() => WaitForReadyAsync(arrival, elapsed));
        if (Arrived is null)
        {
            Trace.TraceError("No submission receiver is available for watched image {0}.", path);
            arrival.Cancel();
            session.Arrivals.Remove(path);
            arrival.Dispose();
            return;
        }
        Arrived.Invoke(arrival);
    }

    public void CompleteArrival(WatchArrival arrival)
    {
        lock (gate)
        {
            if (folders.TryGetValue(arrival.FolderPath, out FolderSession? session) &&
                session.Arrivals.TryGetValue(arrival.Path, out WatchArrival? current) &&
                ReferenceEquals(arrival, current))
            {
                session.Arrivals.Remove(arrival.Path);
            }
            arrival.Dispose();
        }
    }

    private async Task<bool> WaitForReadyAsync(WatchArrival arrival, Stopwatch elapsed)
    {
        TimeSpan unchangedSince = TimeSpan.Zero;
        (long Length, DateTime LastWrite)? previous = null;
        Exception? lastFailure = null;
        try
        {
            while (elapsed.Elapsed < readinessTimeout)
            {
                arrival.Token.ThrowIfCancellationRequested();
                try
                {
                    using FileStream stream = new(arrival.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    (long, DateTime) current = (stream.Length, File.GetLastWriteTimeUtc(arrival.Path));
                    if (previous != current)
                    {
                        previous = current;
                        unchangedSince = elapsed.Elapsed;
                    }
                    if (current.Item1 > 0 && elapsed.Elapsed - unchangedSince >= settlingTime &&
                        elapsed.Elapsed < readinessTimeout)
                    {
                        return true;
                    }
                    lastFailure = null;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    previous = null;
                    lastFailure = exception;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(100), arrival.Token).ConfigureAwait(false);
            }
            Trace.TraceWarning("Watched image readiness timed out: {0}. {1}", arrival.Path, lastFailure?.Message);
            return false;
        }
        catch (OperationCanceledException) when (arrival.Token.IsCancellationRequested)
        {
            return false;
        }
    }

    internal void ReportMonitoringFailure(string path, Exception exception)
    {
        lock (gate)
        {
            if (folders.TryGetValue(path, out FolderSession? session))
            {
                FailSession(session, session.Watcher, exception);
            }
        }
    }

    private void FailSession(FolderSession session, FileSystemWatcher? source, Exception exception)
    {
        lock (gate)
        {
            if (!IsCurrent(session) || (source is not null && !ReferenceEquals(session.Watcher, source)))
            {
                return;
            }
            Trace.TraceError("Folder monitoring failed for {0}: {1}", session.Path, exception);
            session.Reset();
            FolderMonitoringState state = exception is DirectoryNotFoundException or FileNotFoundException or UnauthorizedAccessException
                ? FolderMonitoringState.Unavailable : FolderMonitoringState.Error;
            session.Status = new(state, exception.Message);
            StatusChanged?.Invoke(session.Path);
        }
    }

    private async Task RecoverAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(recoveryInterval, shutdown.Token).ConfigureAwait(false);
                FolderSession[] candidates;
                lock (gate)
                {
                    candidates = folders.Values.Where(session => session.Enabled).ToArray();
                }
                foreach (FolderSession session in candidates)
                {
                    shutdown.Token.ThrowIfCancellationRequested();
                    if (!Directory.Exists(session.Path))
                    {
                        FailSession(session, null, new DirectoryNotFoundException(session.Path));
                    }
                    bool restart;
                    lock (gate)
                    {
                        restart = IsCurrent(session) && session.Watcher is null;
                    }
                    if (restart)
                    {
                        await StartAsync(session).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
    }

    private static bool IsMonitoringFailure(Exception exception) => exception is
        IOException or UnauthorizedAccessException or ArgumentException or Win32Exception or
        NotSupportedException or System.Security.SecurityException;

    public void PublicationStarting(string path)
    {
        path = NormalizePath(path);
        lock (gate)
        {
            publishing.Add(path);
        }
    }

    public void PublicationFinished(string path, bool published)
    {
        path = NormalizePath(path);
        lock (gate)
        {
            try
            {
                if (published)
                {
                    generated[path] = ImageFileIdentity.Read(path);
                }
            }
            catch (Exception exception) when (IsMonitoringFailure(exception))
            {
                string? parent = System.IO.Path.GetDirectoryName(path);
                if (parent is not null && folders.TryGetValue(parent, out FolderSession? session))
                {
                    FailSession(session, null, exception);
                }
                Trace.TraceError("Could not track a published image {0}: {1}", path, exception);
            }
            finally
            {
                publishing.Remove(path);
                if (publicationArrivals.Remove(path, out HashSet<FolderSession>? waiting) && !published)
                {
                    foreach (FolderSession session in waiting)
                    {
                        if (IsCurrent(session) && session.Watcher is not null && session.Known.Contains(path))
                        {
                            AcceptArrival(session, path);
                        }
                    }
                }
            }
        }
    }

    public bool IsGenerated(string path)
    {
        path = NormalizePath(path);
        lock (gate)
        {
            return IsGeneratedLocked(path);
        }
    }

    private bool IsGeneratedLocked(string path)
    {
        if (!generated.TryGetValue(path, out ImageFileIdentity identity))
        {
            return false;
        }
        try
        {
            if (ImageFileIdentity.Read(path) == identity)
            {
                return true;
            }
            generated.Remove(path);
        }
        catch (Win32Exception exception)
        {
            Trace.TraceWarning("Could not inspect a possible generated image {0}: {1}", path, exception);
        }
        return false;
    }

    public async Task StopAsync()
    {
        Dispose();
        await recovery.ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            shutdown.Cancel();
            foreach (FolderSession session in folders.Values)
            {
                session.Dispose();
            }
            folders.Clear();
        }
    }

    private sealed class FolderSession(string path, bool enabled) : IDisposable
    {
        public string Path { get; } = path;
        public bool Enabled { get; } = enabled;
        public bool Starting { get; set; }
        public FileSystemWatcher? Watcher { get; set; }
        public CancellationTokenSource Cancellation { get; private set; } = new();
        public HashSet<string> Known { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, WatchArrival> Arrivals { get; } = new(StringComparer.OrdinalIgnoreCase);
        public FolderMonitoringStatus Status { get; set; } = new(
            enabled ? FolderMonitoringState.Unavailable : FolderMonitoringState.Disabled, "");

        public void Reset()
        {
            Cancellation.Cancel();
            Watcher?.Dispose();
            Watcher = null;
            Starting = false;
            Arrivals.Clear();
            Known.Clear();
            Cancellation.Dispose();
            Cancellation = new();
        }

        public void Dispose()
        {
            Reset();
            Cancellation.Dispose();
        }
    }
}
