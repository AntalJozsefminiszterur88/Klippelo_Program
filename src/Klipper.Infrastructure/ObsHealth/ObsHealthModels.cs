namespace Klipper.Infrastructure.ObsHealth;

public sealed record PactlSourceInfo(
    string Id,
    string Name,
    string State,
    bool Muted,
    int MaxVolumePercent,
    bool ActivePortUnavailable = false);

public sealed record PactlSourceOutputInfo(
    string Id,
    string SourceId,
    bool Corked,
    bool Muted,
    int MaxVolumePercent,
    string ApplicationName,
    string MediaName);

public sealed record PactlCardInfo(
    string Id,
    string Name,
    string ActiveProfile,
    IReadOnlyList<string> AvailableInputProfiles);

public sealed record ObsInputState(
    string Name,
    string DeviceId,
    bool Muted,
    double VolumeMul,
    IReadOnlyDictionary<int, bool> AudioTracks);

public sealed record ObsWsState(
    bool ReplayActive,
    ObsInputState? Desktop1,
    ObsInputState? Mic1);

public sealed record ObsHealthIssue(
    string Category,
    string Summary);

public sealed record ObsAlertDecision(
    bool ShouldNotify,
    string Urgency,
    string Title,
    string Body,
    bool ShouldPromptRestart,
    bool IsRecovery);

public sealed record ObsHealthSnapshot(
    bool IsEnabled,
    bool ObsRunning,
    bool? ReplayBufferActive,
    bool DesktopAudioHealthy,
    bool MicAudioHealthy,
    IReadOnlyList<ObsHealthIssue> Issues,
    DateTimeOffset? LastCheckedAtUtc,
    string? LastSilentClipName,
    DateTimeOffset? LastRestartAtUtc,
    string? LastRestartMessage);

public sealed record MicResumeGuardStatus(
    bool IsSupported,
    bool IsRunning,
    int TrackedUsbMicCount,
    string? LastMessage,
    DateTimeOffset? LastCheckAtUtc,
    DateTimeOffset? LastRecoveryAtUtc);
