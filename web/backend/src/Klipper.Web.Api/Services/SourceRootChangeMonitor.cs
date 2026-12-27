using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using System.Collections.Concurrent;

namespace Klipper.Web.Api.Services;

public sealed class SourceRootChangeMonitor(IAppSettingsStore settingsStore) : IDisposable
{
    private static readonly char[] DirectorySeparators =
    [
        Path.DirectorySeparatorChar,
        Path.AltDirectorySeparatorChar
    ];

    private readonly object gate = new();
    private FileSystemWatcher? watcher;
    private long revision = 1;
    private readonly string sessionVersion = Guid.NewGuid().ToString("N");
    private readonly ConcurrentDictionary<string, long> contentRevisions = new();

    public string GetContentVersion(ClipFile clip) =>
        $"{clip.ContentVersion}-{sessionVersion}-{contentRevisions.GetValueOrDefault(clip.FullPath)}";

    public void MarkContentChanged(string fullPath)
    {
        contentRevisions.AddOrUpdate(fullPath, 1, (_, current) => current + 1);
        MarkChanged("clip-content-changed");
    }

    public long CurrentRevision => Interlocked.Read(ref revision);

    public DateTimeOffset LastChangedAtUtc { get; private set; } = DateTimeOffset.UtcNow;

    public string LastReason { get; private set; } = "startup";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        await ConfigureAsync(settings.GetActiveSourceRootPath(), cancellationToken);
    }

    public Task ConfigureAsync(string? sourceRootPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (gate)
        {
            DisposeWatcherLocked();

            if (!string.IsNullOrWhiteSpace(sourceRootPath) && Directory.Exists(sourceRootPath))
            {
                watcher = new FileSystemWatcher(sourceRootPath)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                };

                watcher.Created += HandleFileSystemChange;
                watcher.Deleted += HandleFileSystemChange;
                watcher.Renamed += HandleFileSystemChange;
                watcher.Changed += HandleFileSystemChange;
                watcher.EnableRaisingEvents = true;
            }
        }

        MarkChanged("source-root-configured");
        return Task.CompletedTask;
    }

    public void MarkChanged(string reason)
    {
        lock (gate)
        {
            LastReason = reason;
            LastChangedAtUtc = DateTimeOffset.UtcNow;
            Interlocked.Increment(ref revision);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            DisposeWatcherLocked();
        }
    }

    private void HandleFileSystemChange(object sender, FileSystemEventArgs eventArgs)
    {
        // A beépített rögzítő a klipgyökér rejtett ".klipper-incoming" mappájába ír
        // (felvétel közben folyamatosan): az nem a könyvtár tartalma, a felületnek
        // nem kell miatta frissülnie. A kész klip úgyis a játékmappába kerül.
        if (IsInsideInternalFolder(eventArgs.FullPath))
        {
            return;
        }

        MarkContentChanged(eventArgs.FullPath);
    }

    private static bool IsInsideInternalFolder(string fullPath)
    {
        foreach (var segment in fullPath.Split(DirectorySeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment.StartsWith(".klipper-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void DisposeWatcherLocked()
    {
        if (watcher is null)
        {
            return;
        }

        watcher.Created -= HandleFileSystemChange;
        watcher.Deleted -= HandleFileSystemChange;
        watcher.Renamed -= HandleFileSystemChange;
        watcher.Changed -= HandleFileSystemChange;
        watcher.Dispose();
        watcher = null;
    }
}
