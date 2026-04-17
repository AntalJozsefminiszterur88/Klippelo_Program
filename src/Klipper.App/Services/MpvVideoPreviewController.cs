using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Klipper.App.Services;

public sealed class MpvVideoPreviewController : IVideoPreviewController
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object snapshotGate = new();
    private readonly string? mpvExecutablePath;
    private long nextRequestId;
    private Process? mpvProcess;
    private string? ipcEndpoint;
    private string? inputConfigPath;
    private Stream? commandStream;
    private StreamWriter? commandWriter;
    private StreamReader? commandReader;
    private Stream? observationStream;
    private CancellationTokenSource? observationCts;
    private Task? observationTask;
    private PlaybackSnapshot playbackSnapshot = new(null, null, null, null, null);
    private IReadOnlyList<string> pendingPlaylist = Array.Empty<string>();
    private int pendingPlaylistIndex;
    private IntPtr hostHandle;
    private string? hostHandleDescriptor;
    private bool disposed;

    public MpvVideoPreviewController()
    {
        if (!IsSupportedPlatform())
        {
            UpdateStatus("A beágyazott preview most csak Windowson és X11-es Linuxon támogatott.");
            return;
        }

        mpvExecutablePath = ResolveMpvExecutable();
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
        && HostDescriptorIsSupported(hostHandleDescriptor);

    public string StatusMessage { get; private set; } = "Preview inicializálása...";

    public void AttachToHost(IntPtr handle, string handleDescriptor)
    {
        if (disposed)
        {
            return;
        }

        hostHandle = handle;
        hostHandleDescriptor = handleDescriptor;

        if (!HostDescriptorIsSupported(handleDescriptor))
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
        TerminatePlayerImmediately();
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
            TerminatePlayerImmediately();
            return;
        }

        try
        {
            await gate.WaitAsync();
            if (disposed)
            {
                TerminatePlayerImmediately();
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
        {
            throw new InvalidOperationException("Az mpv nincs telepítve vagy nincs a PATH-ban.");
        }

        if (!IsAvailable)
        {
            throw new InvalidOperationException(BuildUnavailableMessage());
        }

        if (pendingPlaylist.Count == 0)
        {
            throw new InvalidOperationException("Nincs betöltött klip a previewhoz.");
        }

        if (mpvProcess is { HasExited: false })
        {
            return;
        }

        ipcEndpoint = BuildIpcEndpoint();
        inputConfigPath = CreateInputConfigFile();
        var arguments = BuildArguments(hostHandle, ipcEndpoint, pendingPlaylist, pendingPlaylistIndex);

        var startInfo = new ProcessStartInfo
        {
            FileName = mpvExecutablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        mpvProcess = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Nem sikerült elindítani az mpv preview folyamatot.");

        _ = Task.Run(async () =>
        {
            try
            {
                var outStr = await mpvProcess.StandardOutput.ReadToEndAsync();
                System.IO.File.AppendAllText("/tmp/mpv_out.log", outStr);
            }
            catch {}
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var errStr = await mpvProcess.StandardError.ReadToEndAsync();
                System.IO.File.AppendAllText("/tmp/mpv_err.log", errStr);
            }
            catch {}
        });

        try
        {
            await WaitForIpcReadyLockedAsync(cancellationToken);
            await StartObservationLockedAsync(cancellationToken);
        }
        catch
        {
            await StopPlayerLockedAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task StopPlayerLockedAsync(CancellationToken cancellationToken)
    {
        await StopObservationLockedAsync();

        try
        {
            if (mpvProcess is { HasExited: false } && !string.IsNullOrWhiteSpace(ipcEndpoint))
            {
                await TrySendCommandLockedAsync(new object[] { "quit" }, cancellationToken);
            }
        }
        catch
        {
        }

        if (commandStream is not null)
        {
            try { commandStream.Dispose(); } catch {}
            commandStream = null;
            commandWriter = null;
            commandReader = null;
        }

        if (mpvProcess is null)
        {
            CleanupIpcEndpoint();
            CleanupInputConfig();
            return;
        }

        try
        {
            if (!mpvProcess.HasExited)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try
                {
                    await mpvProcess.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    mpvProcess.Kill(entireProcessTree: true);
                    await mpvProcess.WaitForExitAsync(cancellationToken);
                }
            }
        }
        finally
        {
            mpvProcess.Dispose();
            mpvProcess = null;
            CleanupIpcEndpoint();
            CleanupInputConfig();
        }
    }

    private async Task WaitForIpcReadyLockedAsync(CancellationToken cancellationToken)
    {
        if (ipcEndpoint is null)
        {
            throw new InvalidOperationException("Az mpv IPC végpont nem jött létre.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        while (!timeout.IsCancellationRequested)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var pipe = new NamedPipeClientStream(
                        ".",
                        ipcEndpoint,
                        PipeDirection.InOut,
                        PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(timeout.Token);
                    commandStream = pipe;
                }
                else if (File.Exists(ipcEndpoint))
                {
                    commandStream = await ConnectUnixSocketAsync(ipcEndpoint, timeout.Token);
                }

                if (commandStream is not null)
                {
                    commandWriter = new StreamWriter(commandStream, new UTF8Encoding(false), 1024, leaveOpen: true)
                    {
                        NewLine = "\n",
                        AutoFlush = true
                    };
                    commandReader = new StreamReader(commandStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);
                    return;
                }
            }
            catch (Exception) when (!timeout.IsCancellationRequested)
            {
            }

            await Task.Delay(100, timeout.Token);
        }

        throw new TimeoutException("Az mpv preview nem allt keszre idoben.");
    }

    private async Task SendCommandLockedAsync(object[] command, CancellationToken cancellationToken, bool isAsync = false)
    {
        var response = await SendCommandInternalLockedAsync(command, cancellationToken, isAsync);
        if (!string.Equals(response.Error, "success", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(response.Error);
        }
    }

    private async Task TrySendCommandLockedAsync(object[] command, CancellationToken cancellationToken, bool isAsync = false)
    {
        _ = await SendCommandInternalLockedAsync(command, cancellationToken, isAsync);
    }

    private async Task<MpvResponse> SendCommandInternalLockedAsync(object[] command, CancellationToken cancellationToken, bool isAsync = false)
    {
        if (ipcEndpoint is null || commandStream is null || commandWriter is null || commandReader is null)
        {
            throw new InvalidOperationException("Az mpv IPC nincs inicializálva vagy a kapcsolat megszűnt.");
        }

        var requestId = Interlocked.Increment(ref nextRequestId);
        var requestObj = isAsync
            ? (object)new { command, request_id = requestId, async = true }
            : (object)new { command, request_id = requestId };
        var payload = JsonSerializer.Serialize(requestObj);

        System.IO.File.AppendAllText("/tmp/klipper_ipc.log", $"[IPC SEND] {payload}\n");
        await commandWriter.WriteLineAsync(payload.AsMemory(), cancellationToken);

        while (true)
        {
            var responseLine = await commandReader.ReadLineAsync(cancellationToken)
                ?? throw new InvalidOperationException("Az mpv nem adott valaszt az IPC parancsra.");

            System.IO.File.AppendAllText("/tmp/klipper_ipc.log", $"[IPC RECV] {responseLine}\n");

            var response = JsonSerializer.Deserialize<MpvResponse>(responseLine)
                ?? throw new InvalidOperationException("Az mpv válaszát nem sikerült feldolgozni.");

            if (response.RequestId == requestId && response.Error is not null)
            {
                return response;
            }
        }
    }

    private static async Task<Stream> ConnectUnixSocketAsync(string path, CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool IsSupportedPlatform()
    {
        return OperatingSystem.IsWindows() || OperatingSystem.IsLinux();
    }

    private static string? ResolveMpvExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "mpv.exe"),
                Path.Combine(AppContext.BaseDirectory, "mpv", "mpv.exe"),
                "mpv.exe",
                "mpv"
            };

            return candidates.FirstOrDefault(ExecutableExists);
        }

        var linuxCandidates = new[]
        {
            "/usr/bin/mpv",
            "/usr/local/bin/mpv",
            "mpv"
        };

        return linuxCandidates.FirstOrDefault(ExecutableExists);
    }

    private static bool ExecutableExists(string candidate)
    {
        if (Path.IsPathRooted(candidate))
        {
            return File.Exists(candidate);
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var executableExtensions = OperatingSystem.IsWindows()
            ? new[] { string.Empty, ".exe", ".cmd", ".bat" }
            : new[] { string.Empty };

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in executableExtensions)
            {
                var probe = Path.Combine(directory, candidate.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                    ? candidate
                    : $"{candidate}{extension}");

                if (File.Exists(probe))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool HostDescriptorIsSupported(string? descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return string.Equals(descriptor, "HWND", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(descriptor, "X11", StringComparison.OrdinalIgnoreCase)
            || string.Equals(descriptor, "XID", StringComparison.OrdinalIgnoreCase);
    }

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

        if (!HostDescriptorIsSupported(hostHandleDescriptor))
        {
            return $"A preview host ezen a rendszeren nem támogatott. (descriptor={hostHandleDescriptor})";
        }

        return $"A preview most nem érhető el. (hostHandle={hostHandle}, disposed={disposed})";
    }

    private string BuildIpcEndpoint()
    {
        if (OperatingSystem.IsWindows())
        {
            return $"klipper-mpv-{Guid.NewGuid():N}";
        }

        return Path.Combine(Path.GetTempPath(), $"klipper-mpv-{Guid.NewGuid():N}.sock");
    }

    private IReadOnlyList<string> BuildArguments(
        IntPtr handle,
        string endpoint,
        IReadOnlyList<string> playlist,
        int startIndex)
    {
        var wid = OperatingSystem.IsWindows()
            ? unchecked((uint)handle.ToInt64()).ToString(CultureInfo.InvariantCulture)
            : handle.ToInt64().ToString(CultureInfo.InvariantCulture);

        var arguments = new List<string>
        {
            "--no-config",
            "--idle=yes",
            "--force-window=immediate",
            "--keep-open=no",
            "--no-border",
            "--no-title-bar",
            "--terminal=no",
            "--no-input-default-bindings",
            "--input-cursor=yes",
            "--input-vo-keyboard=yes",
            "--osc=no",
            "--audio-display=no",
            "--msg-level=all=no",
            $"--wid={wid}",
            $"--input-ipc-server={endpoint}"
        };

        if (!string.IsNullOrWhiteSpace(inputConfigPath))
        {
            arguments.Add($"--input-conf={inputConfigPath}");
        }

        if (playlist.Count > 1)
        {
            arguments.Add($"--playlist-start={Math.Clamp(startIndex, 0, playlist.Count - 1).ToString(CultureInfo.InvariantCulture)}");
        }

        foreach (var filePath in playlist)
        {
            arguments.Add(filePath);
        }

        return arguments;
    }

    private void CleanupIpcEndpoint()
    {
        CleanupIpcEndpoint(ipcEndpoint);
        ipcEndpoint = null;
    }

    private void CleanupInputConfig()
    {
        var configPath = inputConfigPath;
        inputConfigPath = null;

        if (string.IsNullOrWhiteSpace(configPath))
        {
            return;
        }

        try
        {
            if (File.Exists(configPath))
            {
                File.Delete(configPath);
            }
        }
        catch
        {
        }
    }

    private static void CleanupIpcEndpoint(string? endpoint)
    {
        if (!OperatingSystem.IsWindows()
            && !string.IsNullOrWhiteSpace(endpoint)
            && File.Exists(endpoint))
        {
            try
            {
                File.Delete(endpoint);
            }
            catch
            {
            }
        }
    }

    private void UpdateStatus(string message)
    {
        StatusMessage = message;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TerminatePlayerImmediately()
    {
        var process = Interlocked.Exchange(ref mpvProcess, null);
        var endpoint = ipcEndpoint;
        ipcEndpoint = null;

        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
            finally
            {
                try
                {
                    process.Dispose();
                }
                catch
                {
                }
            }
        }

        CleanupIpcEndpoint(endpoint);
        CleanupInputConfig();
    }

    private async Task StartObservationLockedAsync(CancellationToken cancellationToken)
    {
        await StopObservationLockedAsync();

        if (ipcEndpoint is null)
        {
            return;
        }

        observationCts = new CancellationTokenSource();
        var observationToken = observationCts.Token;
        var endpoint = ipcEndpoint;

        observationTask = Task.Run(
            () => ObservePlaybackAsync(endpoint, observationToken),
            cancellationToken);
    }

    private async Task StopObservationLockedAsync()
    {
        var cts = observationCts;
        observationCts = null;

        try
        {
            cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            observationStream?.Dispose();
        }
        catch
        {
        }
        finally
        {
            observationStream = null;
        }

        var task = observationTask;
        observationTask = null;

        if (task is null)
        {
            cts?.Dispose();
            return;
        }

        try
        {
            await task;
        }
        catch
        {
        }
        finally
        {
            cts?.Dispose();
        }
    }

    private async Task ObservePlaybackAsync(string endpoint, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await ConnectObservationStreamAsync(endpoint, cancellationToken);
            observationStream = stream;

            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
            {
                NewLine = "\n",
                AutoFlush = true
            };
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);

            foreach (var property in new[] { "playlist-pos", "path", "time-pos", "duration", "pause" })
            {
                var request = JsonSerializer.Serialize(new
                {
                    command = new object[] { "observe_property", Interlocked.Increment(ref nextRequestId), property }
                });

                await writer.WriteLineAsync(request.AsMemory(), cancellationToken);
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;

                if (!root.TryGetProperty("event", out var eventElement)
                    || !string.Equals(eventElement.GetString(), "property-change", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!root.TryGetProperty("name", out var nameElement))
                {
                    continue;
                }

                var propertyName = nameElement.GetString();
                var hasData = root.TryGetProperty("data", out var dataElement);
                HandleObservedPropertyChange(propertyName, hasData ? dataElement : default);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
        }
        finally
        {
            if (observationStream is not null)
            {
                try
                {
                    observationStream.Dispose();
                }
                catch
                {
                }

                observationStream = null;
            }
        }
    }

    private async Task<Stream> ConnectObservationStreamAsync(string endpoint, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(
                ".",
                endpoint,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);
            await pipe.ConnectAsync(cancellationToken);
            return pipe;
        }

        return await ConnectUnixSocketAsync(endpoint, cancellationToken);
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

    private static string CreateInputConfigFile()
    {
        var configPath = Path.Combine(Path.GetTempPath(), $"klipper-mpv-input-{Guid.NewGuid():N}.conf");
        File.WriteAllLines(configPath,
        [
            "MBTN_LEFT cycle pause",
            "LEFT playlist-prev",
            "RIGHT playlist-next"
        ]);

        return configPath;
    }

    private static int? ReadInteger(JsonElement? data)
    {
        if (data is not JsonElement element)
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt32(out var value) => value,
            JsonValueKind.String when int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) => value,
            _ => null
        };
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

    private static bool PathsEqual(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        try
        {
            return string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                comparison);
        }
        catch
        {
            return string.Equals(left, right, comparison);
        }
    }

    private static string? ReadString(JsonElement? data)
    {
        if (data is not JsonElement element)
        {
            return null;
        }

        return element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;
    }

    private static double? ReadDouble(JsonElement? data)
    {
        if (data is not JsonElement element)
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetDouble(out var value) => value,
            JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) => value,
            _ => null
        };
    }

    private static bool? ReadBoolean(JsonElement? data)
    {
        if (data is not JsonElement element)
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(element.GetString(), out var value) => value,
            _ => null
        };
    }

    private sealed record MpvResponse(
        string? Error,
        JsonElement Data,
        [property: JsonPropertyName("request_id")] long? RequestId);
}
