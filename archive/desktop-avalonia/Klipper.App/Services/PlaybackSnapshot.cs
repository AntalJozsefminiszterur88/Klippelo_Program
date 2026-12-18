namespace Klipper.App.Services;

public sealed record PlaybackSnapshot(
    int? PlaylistPosition,
    string? FilePath,
    double? PositionSeconds,
    double? DurationSeconds,
    bool? IsPaused);
