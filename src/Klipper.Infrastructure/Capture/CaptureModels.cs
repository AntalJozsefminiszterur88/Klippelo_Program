using Klipper.Core.Models;

namespace Klipper.Infrastructure.Capture;

public sealed record CaptureAudioSourceStatus(
    bool Enabled = false,
    bool Connected = false,
    double LevelDb = -120,
    double SilentSeconds = 0);

/// <summary>A beépített rögzítő pillanatnyi állapota (ezt kapja a webes felület).</summary>
public sealed record CaptureStatusSnapshot
{
    public static CaptureStatusSnapshot Disabled { get; } = new();

    /// <summary>A klipforrás mód "builtin".</summary>
    public bool ModeEnabled { get; init; }

    /// <summary>Megvan a klipper-capture bináris.</summary>
    public bool EngineAvailable { get; init; }

    public string? EnginePath { get; init; }

    public string? EngineVersion { get; init; }

    /// <summary>disabled | missing | stopped | starting | capturing | error</summary>
    public string State { get; init; } = "disabled";

    public string? Error { get; init; }

    /// <summary>A felhasználó kézzel állította le (a Start gombig úgy is marad).</summary>
    public bool StoppedByUser { get; init; }

    public double Fps { get; init; }

    public int TargetFps { get; init; }

    public long FramesDropped { get; init; }

    public string Encoder { get; init; } = string.Empty;

    public string VideoBackend { get; init; } = string.Empty;

    public int Width { get; init; }

    public int Height { get; init; }

    public double BufferSeconds { get; init; }

    public long BufferBytes { get; init; }

    public double BufferTargetSeconds { get; init; }

    public CaptureAudioSourceStatus SystemAudio { get; init; } = new();

    public CaptureAudioSourceStatus Microphone { get; init; } = new();

    public bool Recording { get; init; }

    public string? RecordingPath { get; init; }

    public double RecordingSeconds { get; init; }

    public string? LastSavedClip { get; init; }

    public DateTimeOffset? LastSavedAtUtc { get; init; }

    public double? LastSavedSeconds { get; init; }

    public string? LastSaveError { get; init; }

    public string? HotkeyWarning { get; init; }

    /// <summary>
    /// Linux: a villódzásmentes KMS rögzítéshez a segédprogramnak jogosultság kell;
    /// amíg nincs meg, a lassabb X11 tartalék megoldás fut.
    /// </summary>
    public bool NeedsScreenPermission { get; init; }

    public int RestartCount { get; init; }

    public int ShortClipSeconds { get; init; } = 15;

    public int LongClipSeconds { get; init; } = 30;

    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record CaptureMonitorInfo(string Id, string Name, int Width, int Height, int Refresh, bool Primary);

public sealed record CaptureAudioDeviceInfo(string Id, string Name, bool IsDefault);

public sealed record CaptureDeviceList(
    IReadOnlyList<CaptureMonitorInfo> Monitors,
    IReadOnlyList<CaptureAudioDeviceInfo> AudioOutputs,
    IReadOnlyList<CaptureAudioDeviceInfo> AudioInputs)
{
    public static CaptureDeviceList Empty { get; } = new([], [], []);
}

/// <summary>
/// A rögzítő motor kezelőfelülete: a backend többi része ezen keresztül éri el,
/// függetlenül attól, hogy mögötte melyik platform natív motorja fut.
/// </summary>
public interface ICaptureEngine
{
    event Action<CaptureStatusSnapshot>? StatusChanged;

    CaptureStatusSnapshot GetStatus();

    Task ReloadSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default);

    Task<CaptureDeviceList> ListDevicesAsync(CancellationToken cancellationToken = default);

    Task StartCaptureAsync(CancellationToken cancellationToken = default);

    Task StopCaptureAsync(CancellationToken cancellationToken = default);

    Task RestartCaptureAsync(CancellationToken cancellationToken = default);

    Task SaveReplayAsync(int seconds, string suffix, CancellationToken cancellationToken = default);

    Task<string> StartRecordingAsync(CancellationToken cancellationToken = default);

    Task StopRecordingAsync(CancellationToken cancellationToken = default);
}

public sealed class CaptureEngineException(string message) : InvalidOperationException(message);
