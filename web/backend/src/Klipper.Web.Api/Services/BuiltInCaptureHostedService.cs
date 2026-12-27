using System.Text.Json;
using System.Text.Json.Nodes;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Capture;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Web.Api.Services;

/// <summary>
/// A beépített rögzítő (klipper-capture) felügyelője. "builtin" klipforrás módban
/// elindítja a natív motort, átadja neki a beállításokat, újraindítja, ha
/// összeomlik, és élő állapotot ad a webes felületnek. A kész klipeket a motor a
/// bejövő mappába teszi, ahonnan a meglévő szortírozó viszi tovább a játékmappába.
/// </summary>
public sealed class BuiltInCaptureHostedService(
    IAppSettingsStore settingsStore,
    AppDataPaths appDataPaths,
    IHostEnvironment environment,
    ILogger<BuiltInCaptureHostedService> logger) : BackgroundService, ICaptureEngine
{
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultDevicePollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DeviceListCacheTime = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object statusLock = new();

    private CaptureStatusSnapshot status = CaptureStatusSnapshot.Disabled;
    private CaptureEngineClient? client;
    private AppSettings? currentSettings;
    private string? appliedConfigJson;
    private string? engineVersion;
    private bool stoppedByUser;
    private bool startedByUser;
    private int restartCount;
    private int consecutiveFailures;
    private DateTimeOffset nextStartAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset lastDefaultDevicePollUtc = DateTimeOffset.MinValue;
    private string? lastDefaultSink;
    private string? lastDefaultSource;
    private CaptureDeviceList? cachedDevices;
    private DateTimeOffset cachedDevicesAtUtc = DateTimeOffset.MinValue;
    private TaskCompletionSource wake = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event Action<CaptureStatusSnapshot>? StatusChanged;

    public CaptureStatusSnapshot GetStatus()
    {
        lock (statusLock)
        {
            return status;
        }
    }

    /// <summary>Igaz, ha a beépített rögzítőnek ezekkel a beállításokkal futnia kell.</summary>
    public static bool IsConfigured(AppSettings settings) =>
        ClipSourceModes.Is(settings.ClipSourceMode, ClipSourceModes.BuiltIn)
        && !string.IsNullOrWhiteSpace(settings.SourceRootPath);

    // ------------------------------------------------------------------ vezérlés

    public async Task ReloadSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            currentSettings = settings;
            nextStartAttemptUtc = DateTimeOffset.MinValue;
            consecutiveFailures = 0;
        }
        finally
        {
            gate.Release();
        }

        // A motor (újra)indítása másodpercekig tarthat: nem a beállítások mentése
        // várja meg, hanem a háttérciklus végzi el, az állapot pedig élőben érkezik.
        Wake();
    }

    public async Task StartCaptureAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            stoppedByUser = false;
            startedByUser = true;
            nextStartAttemptUtc = DateTimeOffset.MinValue;
            consecutiveFailures = 0;
            await ReconcileAsync(cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task StopCaptureAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            stoppedByUser = true;
            startedByUser = false;
            await ReconcileAsync(cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task RestartCaptureAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await DropClientAsync();
            stoppedByUser = false;
            nextStartAttemptUtc = DateTimeOffset.MinValue;
            consecutiveFailures = 0;
            await ReconcileAsync(cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SaveReplayAsync(int seconds, string suffix, CancellationToken cancellationToken = default)
    {
        var engine = client ?? throw new CaptureEngineException("A beépített rögzítő nem fut.");
        await engine.SendAsync(
            "save_replay",
            new JsonObject { ["seconds"] = seconds, ["suffix"] = suffix, ["trigger"] = "ui" },
            cancellationToken: cancellationToken);
    }

    public async Task<string> StartRecordingAsync(CancellationToken cancellationToken = default)
    {
        var engine = client ?? throw new CaptureEngineException("A beépített rögzítő nem fut.");
        var reply = await engine.SendAsync("start_recording", cancellationToken: cancellationToken);
        return reply.TryGetProperty("path", out var path) ? path.GetString() ?? string.Empty : string.Empty;
    }

    public async Task StopRecordingAsync(CancellationToken cancellationToken = default)
    {
        var engine = client ?? throw new CaptureEngineException("A beépített rögzítő nem fut.");
        await engine.SendAsync("stop_recording", timeout: TimeSpan.FromSeconds(30), cancellationToken: cancellationToken);
    }

    public async Task<CaptureDeviceList> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        if (cachedDevices is not null && DateTimeOffset.UtcNow - cachedDevicesAtUtc < DeviceListCacheTime)
        {
            return cachedDevices;
        }

        var running = client;
        JsonElement reply;
        if (running is not null && !running.HasExited)
        {
            reply = await running.SendAsync("list_devices", timeout: TimeSpan.FromSeconds(15), cancellationToken: cancellationToken);
        }
        else
        {
            // A motor nem fut (más mód, vagy a felhasználó leállította): az eszközlista
            // kedvéért röviden elindítunk egyet.
            var path = CaptureEngineLocator.Find(appDataPaths)
                ?? throw new CaptureEngineException("A beépített rögzítő (klipper-capture) nincs telepítve.");
            await using var temporary = CaptureEngineClient.Start(path);
            reply = await temporary.SendAsync("list_devices", timeout: TimeSpan.FromSeconds(15), cancellationToken: cancellationToken);
        }

        var devices = ParseDevices(reply);
        cachedDevices = devices;
        cachedDevicesAtUtc = DateTimeOffset.UtcNow;
        return devices;
    }

    /// <summary>
    /// Linux: megadja a KMS segédprogramnak a képernyő olvasásához szükséges
    /// jogosultságot (pkexec jelszóablakkal), majd újraindítja a rögzítést.
    /// </summary>
    public async Task<(bool Ok, string Message)> GrantScreenPermissionAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            return (false, "Erre csak Linuxon van szükség.");
        }

        var enginePath = CaptureEngineLocator.Find(appDataPaths);
        if (enginePath is null)
        {
            return (false, "A beépített rögzítő (klipper-capture) nincs telepítve.");
        }

        var helper = CaptureEngineLocator.GetKmsHelperPath(enginePath);
        if (!File.Exists(helper))
        {
            return (false, $"Nem található a segédprogram: {helper}");
        }

        var result = await ObsProcessRestarter.RunShortAsync(
            "pkexec",
            ["setcap", "cap_sys_admin+ep", helper],
            cancellationToken,
            timeoutMs: 120000);
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.StdErr) ? $"kilépési kód: {result.ExitCode}" : result.StdErr.Trim();
            return (false, $"A jogosultság megadása nem sikerült ({detail}). Kézzel: sudo setcap cap_sys_admin+ep \"{helper}\"");
        }

        await RestartCaptureAsync(cancellationToken);
        return (true, "A jogosultság megvan, a rögzítés újraindult.");
    }

    // ------------------------------------------------------------- háttérciklus

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (environment.IsEnvironment("Testing"))
        {
            return;
        }

        // Ne a szerver indulását tartsa fel a motor elindítása.
        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            // Az ébresztőt a munka ELŐTT fogjuk meg: ami közben érkezik, az a
            // következő kört azonnal elindítja, nem vész el.
            var signal = Volatile.Read(ref wake);

            try
            {
                await gate.WaitAsync(stoppingToken);
                try
                {
                    await ReconcileAsync(stoppingToken);
                }
                finally
                {
                    gate.Release();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Váratlan hiba a beépített rögzítő felügyeletében.");
            }

            try
            {
                await Task.WhenAny(signal.Task, Task.Delay(ReconcileInterval, stoppingToken));
                stoppingToken.ThrowIfCancellationRequested();
                if (signal.Task.IsCompleted)
                {
                    Interlocked.CompareExchange(
                        ref wake,
                        new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                        signal);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await gate.WaitAsync(CancellationToken.None);
        try
        {
            await DropClientAsync();
        }
        finally
        {
            gate.Release();
        }
    }

    // Mindig a gate alatt fut.
    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var settings = currentSettings ??= await settingsStore.LoadAsync(cancellationToken);
        var capture = settings.BuiltInCapture ?? new BuiltInCaptureSettings();
        var modeEnabled = IsConfigured(settings);
        var shouldRun = modeEnabled && ((capture.AutoStart && !stoppedByUser) || startedByUser);

        if (client is { HasExited: true })
        {
            var tail = LastLine(client.GetStderrTail());
            logger.LogWarning("A beépített rögzítő váratlanul kilépett. {Tail}", tail);
            await DropClientAsync();
            restartCount++;
            consecutiveFailures++;
            nextStartAttemptUtc = DateTimeOffset.UtcNow + Backoff(consecutiveFailures);
            UpdateStatus(previous => previous with
            {
                State = "error",
                Error = string.IsNullOrWhiteSpace(tail) ? "A rögzítő váratlanul kilépett, újraindítom." : tail,
                RestartCount = restartCount,
            });
        }

        if (!shouldRun)
        {
            if (client is not null)
            {
                await DropClientAsync();
            }

            var enginePath = modeEnabled ? CaptureEngineLocator.Find(appDataPaths) : null;
            UpdateStatus(_ => new CaptureStatusSnapshot
            {
                ModeEnabled = modeEnabled,
                EngineAvailable = enginePath is not null,
                EnginePath = enginePath,
                EngineVersion = engineVersion,
                State = !modeEnabled ? "disabled" : enginePath is null ? "missing" : "stopped",
                StoppedByUser = stoppedByUser,
                RestartCount = restartCount,
                ShortClipSeconds = capture.ShortClipSeconds,
                LongClipSeconds = capture.LongClipSeconds,
                TargetFps = capture.Fps,
            });
            return;
        }

        if (client is null)
        {
            if (DateTimeOffset.UtcNow < nextStartAttemptUtc)
            {
                return;
            }

            await StartClientAsync(settings, cancellationToken);
            return;
        }

        var wantedConfig = CaptureConfigBuilder.Build(settings, client.ExecutablePath).ToJsonString();
        if (!string.Equals(wantedConfig, appliedConfigJson, StringComparison.Ordinal))
        {
            await ApplyConfigAsync(client, settings, cancellationToken);
        }

        await FollowDefaultAudioDevicesAsync(capture, cancellationToken);
    }

    private async Task StartClientAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var capture = settings.BuiltInCapture ?? new BuiltInCaptureSettings();
        var enginePath = CaptureEngineLocator.Find(appDataPaths);
        if (enginePath is null)
        {
            nextStartAttemptUtc = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
            UpdateStatus(_ => new CaptureStatusSnapshot
            {
                ModeEnabled = true,
                EngineAvailable = false,
                State = "missing",
                Error = "A beépített rögzítő (klipper-capture) nincs telepítve ehhez a példányhoz.",
                RestartCount = restartCount,
                ShortClipSeconds = capture.ShortClipSeconds,
                LongClipSeconds = capture.LongClipSeconds,
                TargetFps = capture.Fps,
            });
            return;
        }

        CaptureEngineClient? started = null;
        try
        {
            var incoming = Directory.CreateDirectory(settings.GetBuiltInIncomingPath());
            if (OperatingSystem.IsWindows() && !incoming.Attributes.HasFlag(FileAttributes.Hidden))
            {
                // Linuxon a pont rejti el; Windowson külön jelölni kell.
                incoming.Attributes |= FileAttributes.Hidden;
            }

            started = CaptureEngineClient.Start(enginePath);
            started.EventReceived += OnEngineEvent;
            started.Exited += Wake;

            var hello = await started.SendAsync("hello", timeout: TimeSpan.FromSeconds(10), cancellationToken: cancellationToken);
            var protocol = hello.TryGetProperty("protocol", out var protocolProperty) && protocolProperty.TryGetInt32(out var value)
                ? value
                : 0;
            if (protocol != CaptureEngineClient.ProtocolVersion)
            {
                throw new CaptureEngineException(
                    $"A rögzítő motor protokollja ({protocol}) nem egyezik a programéval ({CaptureEngineClient.ProtocolVersion}). Frissítsd a programot.");
            }

            engineVersion = hello.TryGetProperty("version", out var versionProperty) ? versionProperty.GetString() : null;

            UpdateStatus(_ => new CaptureStatusSnapshot
            {
                ModeEnabled = true,
                EngineAvailable = true,
                EnginePath = enginePath,
                EngineVersion = engineVersion,
                State = "starting",
                RestartCount = restartCount,
                ShortClipSeconds = capture.ShortClipSeconds,
                LongClipSeconds = capture.LongClipSeconds,
                TargetFps = capture.Fps,
            });

            await ApplyConfigAsync(started, settings, cancellationToken);
            client = started;
            started = null;
            logger.LogInformation("A beépített rögzítő elindult: {Path} ({Version})", enginePath, engineVersion);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            consecutiveFailures++;
            nextStartAttemptUtc = DateTimeOffset.UtcNow + Backoff(consecutiveFailures);
            var tail = started is null ? string.Empty : LastLine(started.GetStderrTail());
            var message = string.IsNullOrWhiteSpace(tail) ? error.Message : $"{error.Message} ({tail})";
            logger.LogWarning("A beépített rögzítő nem indult el: {Message}", message);
            UpdateStatus(previous => previous with
            {
                ModeEnabled = true,
                EngineAvailable = true,
                EnginePath = enginePath,
                State = "error",
                Error = message,
            });
        }
        finally
        {
            if (started is not null)
            {
                started.EventReceived -= OnEngineEvent;
                started.Exited -= Wake;
                await started.DisposeAsync();
            }
        }
    }

    private async Task ApplyConfigAsync(CaptureEngineClient engine, AppSettings settings, CancellationToken cancellationToken)
    {
        var config = CaptureConfigBuilder.Build(settings, engine.ExecutablePath);
        var configJson = config.ToJsonString();
        await engine.SendAsync(
            "start",
            new JsonObject { ["config"] = config },
            timeout: TimeSpan.FromSeconds(30),
            cancellationToken: cancellationToken);
        appliedConfigJson = configJson;
        cachedDevices = null;

        var capture = settings.BuiltInCapture ?? new BuiltInCaptureSettings();
        UpdateStatus(previous => previous with
        {
            ShortClipSeconds = capture.ShortClipSeconds,
            LongClipSeconds = capture.LongClipSeconds,
            TargetFps = capture.Fps,
            HotkeyWarning = null,
        });
    }

    private async Task DropClientAsync()
    {
        var engine = client;
        client = null;
        appliedConfigJson = null;
        if (engine is null)
        {
            return;
        }

        engine.EventReceived -= OnEngineEvent;
        engine.Exited -= Wake;
        try
        {
            await engine.DisposeAsync();
        }
        catch (Exception error)
        {
            logger.LogDebug(error, "Hiba a beépített rögzítő leállítása közben.");
        }
    }

    /// <summary>
    /// Linuxon a PulseAudio/PipeWire alapértelmezett eszközének váltását (fejhallgató
    /// bedugva, EasyEffects elindult) a motor nem mindig követi magától: szólunk neki.
    /// </summary>
    private async Task FollowDefaultAudioDevicesAsync(BuiltInCaptureSettings capture, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux() || client is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - lastDefaultDevicePollUtc < DefaultDevicePollInterval)
        {
            return;
        }

        lastDefaultDevicePollUtc = now;

        var followsSink = capture.CaptureSystemAudio && string.IsNullOrWhiteSpace(capture.SystemAudioDevice);
        var followsSource = capture.CaptureMicrophone && string.IsNullOrWhiteSpace(capture.MicrophoneDevice);
        if (!followsSink && !followsSource)
        {
            return;
        }

        var sink = followsSink ? await ReadPactlAsync("get-default-sink", cancellationToken) : null;
        var source = followsSource ? await ReadPactlAsync("get-default-source", cancellationToken) : null;

        var changed = (sink is not null && lastDefaultSink is not null && sink != lastDefaultSink)
            || (source is not null && lastDefaultSource is not null && source != lastDefaultSource);
        lastDefaultSink = sink ?? lastDefaultSink;
        lastDefaultSource = source ?? lastDefaultSource;

        if (!changed)
        {
            return;
        }

        try
        {
            logger.LogInformation("Megváltozott az alapértelmezett hangeszköz, a rögzítő újracsatlakozik.");
            await client.SendAsync("reconnect_audio", cancellationToken: cancellationToken);
        }
        catch (CaptureEngineException error)
        {
            logger.LogDebug(error, "A hang újracsatlakoztatása nem sikerült.");
        }
    }

    private static async Task<string?> ReadPactlAsync(string command, CancellationToken cancellationToken)
    {
        try
        {
            var result = await ObsProcessRestarter.RunShortAsync("pactl", [command], cancellationToken, timeoutMs: 3000);
            var value = result.StdOut.Trim();
            return result.ExitCode == 0 && value.Length > 0 ? value : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- események

    private void Wake() => Volatile.Read(ref wake).TrySetResult();

    private void OnEngineEvent(string name, JsonElement payload)
    {
        switch (name)
        {
            case "status":
                ApplyEngineStatus(payload);
                break;

            case "replay_saved":
            {
                var path = GetString(payload, "path");
                var seconds = payload.TryGetProperty("seconds", out var secondsProperty) && secondsProperty.TryGetDouble(out var s)
                    ? s
                    : (double?)null;
                logger.LogInformation("Klip mentve: {Path} ({Seconds} mp)", path, seconds);
                UpdateStatus(previous => previous with
                {
                    LastSavedClip = string.IsNullOrWhiteSpace(path) ? null : Path.GetFileName(path),
                    LastSavedAtUtc = DateTimeOffset.UtcNow,
                    LastSavedSeconds = seconds,
                    LastSaveError = null,
                });
                break;
            }

            case "save_failed":
            {
                var message = GetString(payload, "message");
                logger.LogWarning("A klip mentése nem sikerült: {Message}", message);
                UpdateStatus(previous => previous with { LastSaveError = message });
                break;
            }

            case "warning":
                if (GetString(payload, "code") == "hotkeys_unavailable")
                {
                    UpdateStatus(previous => previous with { HotkeyWarning = GetString(payload, "message") });
                }

                break;

            case "log":
            {
                var message = GetString(payload, "message");
                switch (GetString(payload, "level"))
                {
                    case "error":
                        logger.LogError("[klipper-capture] {Message}", message);
                        break;
                    case "warn":
                        logger.LogWarning("[klipper-capture] {Message}", message);
                        break;
                    default:
                        logger.LogInformation("[klipper-capture] {Message}", message);
                        break;
                }

                break;
            }
        }
    }

    private void ApplyEngineStatus(JsonElement payload)
    {
        var state = GetString(payload, "state");
        var backend = GetString(payload, "videoBackend");
        var error = GetString(payload, "error");
        var wantedBackend = (currentSettings?.BuiltInCapture ?? new BuiltInCaptureSettings()).VideoBackend;

        // Linuxon a KMS a jó út; ha helyette az X11 tartalék fut (vagy a KMS-t kérték és
        // nem megy), akkor jó eséllyel a segédprogram jogosultsága hiányzik.
        var needsPermission = OperatingSystem.IsLinux()
            && ((wantedBackend == "auto" && backend.StartsWith("x11", StringComparison.Ordinal))
                || (wantedBackend == "kms" && state == "error"));

        var recording = payload.TryGetProperty("recording", out var recordingProperty) && recordingProperty.ValueKind == JsonValueKind.Object
            ? recordingProperty
            : default;

        UpdateStatus(previous => previous with
        {
            ModeEnabled = true,
            EngineAvailable = true,
            State = string.IsNullOrWhiteSpace(state) ? previous.State : state,
            Error = string.IsNullOrWhiteSpace(error) ? null : error,
            StoppedByUser = false,
            Fps = GetDouble(payload, "fps"),
            TargetFps = (int)GetDouble(payload, "targetFps"),
            FramesDropped = (long)GetDouble(payload, "framesDropped"),
            Encoder = GetString(payload, "encoder"),
            VideoBackend = backend,
            Width = (int)GetDouble(payload, "width"),
            Height = (int)GetDouble(payload, "height"),
            BufferSeconds = GetDouble(payload, "bufferSeconds"),
            BufferBytes = (long)GetDouble(payload, "bufferBytes"),
            BufferTargetSeconds = GetDouble(payload, "bufferTargetSeconds"),
            SystemAudio = ParseAudio(payload, "system"),
            Microphone = ParseAudio(payload, "mic"),
            Recording = recording.ValueKind == JsonValueKind.Object && recording.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.True,
            RecordingPath = recording.ValueKind == JsonValueKind.Object ? NullIfEmpty(GetString(recording, "path")) : null,
            RecordingSeconds = recording.ValueKind == JsonValueKind.Object ? GetDouble(recording, "seconds") : 0,
            NeedsScreenPermission = needsPermission,
            RestartCount = restartCount,
        });

        if (state == "capturing")
        {
            consecutiveFailures = 0;
        }
    }

    private void UpdateStatus(Func<CaptureStatusSnapshot, CaptureStatusSnapshot> update)
    {
        CaptureStatusSnapshot updated;
        lock (statusLock)
        {
            var candidate = update(status) with { UpdatedAtUtc = status.UpdatedAtUtc };
            if (candidate == status)
            {
                return; // nincs érdemi változás: ne ébresszük fel a figyelőket
            }

            status = candidate with { UpdatedAtUtc = DateTimeOffset.UtcNow };
            updated = status;
        }

        try
        {
            StatusChanged?.Invoke(updated);
        }
        catch
        {
            // Egy hibás feliratkozó nem akaszthatja meg a rögzítő felügyeletét.
        }
    }

    // ------------------------------------------------------------------ segédek

    private static TimeSpan Backoff(int failures) => failures switch
    {
        <= 1 => TimeSpan.FromSeconds(2),
        2 => TimeSpan.FromSeconds(5),
        3 => TimeSpan.FromSeconds(10),
        _ => TimeSpan.FromSeconds(30),
    };

    private static string LastLine(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? string.Empty : lines[^1];
    }

    private static string GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static double GetDouble(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.Number
        && property.TryGetDouble(out var value)
            ? value
            : 0;

    private static bool GetBool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.True;

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static CaptureAudioSourceStatus ParseAudio(JsonElement payload, string name)
    {
        if (!payload.TryGetProperty(name, out var source) || source.ValueKind != JsonValueKind.Object)
        {
            return new CaptureAudioSourceStatus();
        }

        return new CaptureAudioSourceStatus(
            Enabled: GetBool(source, "enabled"),
            Connected: GetBool(source, "connected"),
            LevelDb: source.TryGetProperty("levelDb", out _) ? GetDouble(source, "levelDb") : -120,
            SilentSeconds: GetDouble(source, "silentSeconds"));
    }

    private static CaptureDeviceList ParseDevices(JsonElement reply)
    {
        if (!reply.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Object)
        {
            return CaptureDeviceList.Empty;
        }

        var monitors = new List<CaptureMonitorInfo>();
        if (devices.TryGetProperty("monitors", out var monitorArray) && monitorArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in monitorArray.EnumerateArray())
            {
                monitors.Add(new CaptureMonitorInfo(
                    Id: GetString(item, "id"),
                    Name: GetString(item, "name"),
                    Width: (int)GetDouble(item, "width"),
                    Height: (int)GetDouble(item, "height"),
                    Refresh: (int)GetDouble(item, "refresh"),
                    Primary: GetBool(item, "primary")));
            }
        }

        return new CaptureDeviceList(monitors, ParseAudioDevices(devices, "audioOutputs"), ParseAudioDevices(devices, "audioInputs"));
    }

    private static List<CaptureAudioDeviceInfo> ParseAudioDevices(JsonElement devices, string name)
    {
        var list = new List<CaptureAudioDeviceInfo>();
        if (devices.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                list.Add(new CaptureAudioDeviceInfo(GetString(item, "id"), GetString(item, "name"), GetBool(item, "isDefault")));
            }
        }

        return list;
    }
}
