namespace Klipper.Core.Models;

public sealed record ClipTrimResult(
    double OriginalDurationSeconds,
    double OutputDurationSeconds,
    long OutputSizeBytes);
