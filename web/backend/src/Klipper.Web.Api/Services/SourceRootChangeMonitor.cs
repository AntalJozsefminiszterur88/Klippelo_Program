using Klipper.Core.Abstractions;

namespace Klipper.Web.Api.Services;

public sealed class SourceRootChangeMonitor(IAppSettingsStore settingsStore) : IDisposable
{
    private readonly object gate = new();
    private FileSystemWatcher? watcher;
    private long revision = 1;

    public long CurrentRevision => Interlocked.Read(ref revision);

    public DateTimeOffset LastChangedAtUtc { get; private set; } = DateTimeOffset.UtcNow;

    public string LastReason { get; private set; } = "startup";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        await ConfigureAsync(settings.SourceRootPath, cancellationToken);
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
        MarkChanged("filesystem");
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
