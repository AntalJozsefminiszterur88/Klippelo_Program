using System.Text.Json;
using static Klipper.App.Services.MpvValueReader;

namespace Klipper.App.Services;

public sealed class MpvVideoPreviewController : IVideoPreviewController
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object snapshotGate = new();
    private readonly MpvPlayerSession? session;
    private readonly string? mpvExecutablePath;
    private PlaybackSnapshot playbackSnapshot = new(null, null, null, null, null);
    private IReadOnlyList<string> pendingPlaylist = Array.Empty<string>();
    private int pendingPlaylistIndex;
    private IntPtr hostHandle;
    private string? hostHandleDescriptor;
    private bool disposed;

    public MpvVideoPreviewController()
    {
        if (!MpvLaunchOptions.IsSupportedPlatform())
        {
            UpdateStatus("A beágyazott preview most csak Windowson és X11-es Linuxon támogatott.");
            return;
        }

        mpvExecutablePath = MpvLaunchOptions.ResolveMpvExecutable();
        if (mpvExecutablePath is not null) session = new MpvPlayerSession(mpvExecutablePath, HandleObservedPropertyChange);
        UpdateStatus(mpvExecutablePath is null
            ? "Az mpv nincs telepítve vagy nincs a PATH-ban."
            : "A preview panel készen áll.");
    }

    public event EventHandler? StateChanged;

    public bool IsAvailable =>
        !disposed
        &&
        mpvExecutablePath is not null
        && hostHandle != IntPtr.Zero
        && MpvLaunchOptions.HostDescriptorIsSupported(hostHandleDescriptor);

    public string StatusMessage { get; private set; } = "Preview inicializálása...";

    public void AttachToHost(IntPtr handle, string handleDescriptor)
    {
        if (disposed)
        {
            return;
        }

        hostHandle = handle;
        hostHandleDescriptor = handleDescriptor;

        if (!MpvLaunchOptions.HostDescriptorIsSupported(handleDescriptor))
        {
            UpdateStatus("A preview host ezen a rendszeren nem támogatott.");
            return;
        }

        if (mpvExecutablePath is null)
        {
            UpdateStatus("Az mpv nincs telepítve vagy nincs a PATH-ban.");
            return;
        }

        UpdateStatus("A preview felület csatlakozott.");
        _ = RestartPlayerInBackgroundAsync();
    }

    public void DetachFromHost()
    {
        if (disposed)
        {
            return;
        }

        try { System.IO.File.AppendAllText("detach.log", $"DetachFromHost at {DateTime.Now}\n{Environment.StackTrace}\n"); } catch {}

        hostHandle = IntPtr.Zero;
        hostHandleDescriptor = null;
        UpdateStatus("A preview felület levált.");
        _ = StopPlayerInBackgroundAsync();
    }

    public void ReportHostError(string message)
    {
        if (disposed)
        {
            return;
        }

        hostHandle = IntPtr.Zero;
        hostHandleDescriptor = null;
        UpdateStatus(message);
        _ = StopPlayerInBackgroundAsync();
    }

    public async Task LoadPlaylistAsync(
        IReadOnlyList<string> filePaths,
        int startIndex,
        CancellationToken cancellationToken = default)
    {
        if (disposed)
        {
            return;
        }

        var normalizedPaths = filePaths
            .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        pendingPlaylist = normalizedPaths;
        pendingPlaylistIndex = normalizedPaths.Length == 0
            ? 0
            : Math.Clamp(startIndex, 0, normalizedPaths.Length - 1);

        if (normalizedPaths.Length == 0)
        {
            UpdateStatus("Nincs betölthető klip a lejátszási listához.");
            return;
        }

        SetPlaybackSnapshot(new PlaybackSnapshot(
            pendingPlaylistIndex,
            pendingPlaylist[pendingPlaylistIndex],
            0,
            null,
            false));

        if (!IsAvailable)
        {
            UpdateStatus(BuildUnavailableMessage());
            return;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            await StopPlayerLockedAsync(CancellationToken.None);
            await EnsurePlayerRunningLockedAsync(cancellationToken);
            UpdateStatus(Path.GetFileName(pendingPlaylist[pendingPlaylistIndex]));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            System.IO.File.AppendAllText("/tmp/klipper_error.log", $"[ERROR] {DateTime.Now}: {exception}\n");
            UpdateStatus($"Preview hiba: {exception.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int?> GetPlaylistPositionAsync(CancellationToken cancellationToken = default)
    {
        return (await GetPlaybackSnapshotAsync(cancellationToken))?.PlaylistPosition;
    }

    public async Task<PlaybackSnapshot?> GetPlaybackSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (disposed || pendingPlaylist.Count == 0)
        {
            return null;
        }

        await Task.CompletedTask;
        lock (snapshotGate)
        {
            return playbackSnapshot;
        }
    }

    public async Task SelectPlaylistIndexAsync(int index, CancellationToken cancellationToken = default)
    {
        if (disposed || pendingPlaylist.Count == 0)
        {
            return;
        }

        var clampedIndex = Math.Clamp(index, 0, pendingPlaylist.Count - 1);

        if (!IsAvailable)
        {
            UpdateStatus(BuildUnavailableMessage());
            return;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            await EnsurePlayerRunningLockedAsync(cancellationToken);
            await SendCommandLockedAsync(
                new object[] { "set_property", "playlist-pos", clampedIndex },
                cancellationToken);

            pendingPlaylistIndex = clampedIndex;
            SetPlaybackSnapshot(playbackSnapshot with
            {
                PlaylistPosition = pendingPlaylistIndex,
                FilePath = pendingPlaylist[pendingPlaylistIndex],
                PositionSeconds = 0
            });
            UpdateStatus(Path.GetFileName(pendingPlaylist[pendingPlaylistIndex]));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            System.IO.File.AppendAllText("/tmp/klipper_error.log", $"[ERROR] {DateTime.Now}: {exception}\n");
            UpdateStatus($"Preview hiba: {exception.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (disposed)
        {
            return;
        }

        await LoadPlaylistAsync([filePath], 0, cancellationToken);
    }

    public async Task SeekToAsync(double positionSeconds, bool exact = true, bool dropIfBusy = false, CancellationToken cancellationToken = default)
    {
        if (disposed)
        {
            return;
        }

        if (!IsAvailable)
        {
            UpdateStatus(BuildUnavailableMessage());
            return;
        }

        var timeout = dropIfBusy ? 0 : Timeout.Infinite;
        var acquired = await gate.WaitAsync(timeout, cancellationToken);
        if (!acquired)
        {
            return;
        }

        try
        {
            await EnsurePlayerRunningLockedAsync(cancellationToken);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            var seekMode = exact ? "absolute+exact" : "absolute+keyframes";
            await SendCommandLockedAsync(
                new object[] { "seek", Math.Max(0, positionSeconds), seekMode },
                timeoutCts.Token,
                isAsync: true);
            SetPlaybackSnapshot(playbackSnapshot with
            {
                PositionSeconds = Math.Max(0, positionSeconds)
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            System.IO.File.AppendAllText("/tmp/klipper_error.log", $"[ERROR] {DateTime.Now}: {exception}\n");
            UpdateStatus($"Preview hiba: {exception.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task TogglePlayPauseAsync(CancellationToken cancellationToken = default)
    {
        if (disposed)
        {
            return;
        }

        if (!IsAvailable)
        {
            UpdateStatus(BuildUnavailableMessage());
            return;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            await EnsurePlayerRunningLockedAsync(cancellationToken);
            await SendCommandLockedAsync(new object[] { "cycle", "pause" }, cancellationToken);
            SetPlaybackSnapshot(playbackSnapshot with
            {
                IsPaused = !(playbackSnapshot.IsPaused ?? false)
            });
            UpdateStatus(playbackSnapshot.IsPaused == true ? "Lejátszás folytatva." : "Lejátszás megállítva.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            System.IO.File.AppendAllText("/tmp/klipper_error.log", $"[ERROR] {DateTime.Now}: {exception}\n");
            UpdateStatus($"Preview hiba: {exception.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (disposed)
        {
            return;
        }

        if (!IsAvailable)
        {
            UpdateStatus(BuildUnavailableMessage());
            return;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            await EnsurePlayerRunningLockedAsync(cancellationToken);
            await SendCommandLockedAsync(new object[] { "stop" }, cancellationToken);
            SetPlaybackSnapshot(playbackSnapshot with
            {
                PositionSeconds = 0,
                IsPaused = true
            });
            UpdateStatus("A preview leállítva.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            System.IO.File.AppendAllText("/tmp/klipper_error.log", $"[ERROR] {DateTime.Now}: {exception}\n");
            UpdateStatus($"Preview hiba: {exception.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        try { System.IO.File.AppendAllText("dispose.log", $"Dispose called at {DateTime.Now}\n{Environment.StackTrace}\n"); } catch {}

        disposed = true;
        hostHandle = IntPtr.Zero;
        hostHandleDescriptor = null;
        session?.Dispose();
    }

    private async Task RestartPlayerInBackgroundAsync()
    {
        if (disposed)
        {
            return;
        }

        try
        {
            await gate.WaitAsync();
            if (disposed)
            {
                return;
            }

            await StopPlayerLockedAsync(CancellationToken.None);
            if (IsAvailable && pendingPlaylist.Count > 0)
            {
                await EnsurePlayerRunningLockedAsync(CancellationToken.None);
                UpdateStatus(Path.GetFileName(pendingPlaylist[pendingPlaylistIndex]));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            System.IO.File.AppendAllText("/tmp/klipper_error.log", $"[ERROR] {DateTime.Now}: {exception}\n");
            UpdateStatus($"Preview hiba: {exception.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task StopPlayerInBackgroundAsync()
    {
        if (disposed)
        {
            session?.Dispose();
            return;
        }

        try
        {
            await gate.WaitAsync();
            if (disposed)
            {
                session?.Dispose();
                return;
            }

            await StopPlayerLockedAsync(CancellationToken.None);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task EnsurePlayerRunningLockedAsync(CancellationToken cancellationToken)
    {
        if (mpvExecutablePath is null)
            throw new InvalidOperationException("Az mpv nincs telepítve vagy nincs a PATH-ban.");
        if (!IsAvailable) throw new InvalidOperationException(BuildUnavailableMessage());
        if (pendingPlaylist.Count == 0)
            throw new InvalidOperationException("Nincs betöltött klip a previewhoz.");
        await session!.EnsureStartedAsync(hostHandle, pendingPlaylist, pendingPlaylistIndex, cancellationToken);
    }

    private Task StopPlayerLockedAsync(CancellationToken cancellationToken) =>
        session?.StopAsync(cancellationToken) ?? Task.CompletedTask;

    private Task SendCommandLockedAsync(object[] command, CancellationToken cancellationToken, bool isAsync = false) =>
        session?.SendAsync(command, cancellationToken, isAsync)
        ?? Task.FromException(new InvalidOperationException("Az mpv IPC nincs inicializálva vagy a kapcsolat megszűnt."));

    private string BuildUnavailableMessage()
    {
        if (mpvExecutablePath is null)
        {
            return "Az mpv nincs telepítve vagy nincs a PATH-ban.";
        }

        if (hostHandle == IntPtr.Zero)
        {
            return $"A preview felület még nem készült el. (hostHandle=0, disposed={disposed})";
        }

        if (!MpvLaunchOptions.HostDescriptorIsSupported(hostHandleDescriptor))
        {
            return $"A preview host ezen a rendszeren nem támogatott. (descriptor={hostHandleDescriptor})";
        }

        return $"A preview most nem érhető el. (hostHandle={hostHandle}, disposed={disposed})";
    }

    private void UpdateStatus(string message)
    {
        StatusMessage = message;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HandleObservedPropertyChange(string? propertyName, JsonElement data)
    {
        var currentSnapshot = playbackSnapshot;
        var updatedSnapshot = propertyName switch
        {
            "playlist-pos" => currentSnapshot with
            {
                PlaylistPosition = ResolvePlaylistPosition(ReadInteger(data), currentSnapshot.FilePath)
            },
            "path" => currentSnapshot with
            {
                FilePath = ReadString(data),
                PlaylistPosition = ResolvePlaylistPosition(currentSnapshot.PlaylistPosition, ReadString(data))
            },
            "time-pos" => currentSnapshot with
            {
                PositionSeconds = ReadDouble(data)
            },
            "duration" => currentSnapshot with
            {
                DurationSeconds = ReadDouble(data)
            },
            "pause" => currentSnapshot with
            {
                IsPaused = ReadBoolean(data)
            },
            _ => currentSnapshot
        };

        SetPlaybackSnapshot(updatedSnapshot);

        if (updatedSnapshot.PlaylistPosition is int playlistPosition
            && playlistPosition >= 0
            && playlistPosition < pendingPlaylist.Count
            && pendingPlaylistIndex != playlistPosition)
        {
            pendingPlaylistIndex = playlistPosition;
            UpdateStatus(Path.GetFileName(pendingPlaylist[pendingPlaylistIndex]));
        }
    }

    private void SetPlaybackSnapshot(PlaybackSnapshot snapshot)
    {
        lock (snapshotGate)
        {
            playbackSnapshot = snapshot;
        }
    }

    private int? ResolvePlaylistPosition(int? playlistPosition, string? filePath)
    {
        if (playlistPosition is int validPosition
            && validPosition >= 0
            && validPosition < pendingPlaylist.Count)
        {
            return validPosition;
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        for (var index = 0; index < pendingPlaylist.Count; index++)
        {
            if (PathsEqual(pendingPlaylist[index], filePath))
            {
                return index;
            }
        }

        return null;
    }

}
