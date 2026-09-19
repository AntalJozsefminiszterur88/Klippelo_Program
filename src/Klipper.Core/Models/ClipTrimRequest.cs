namespace Klipper.Core.Models;

public sealed record ClipTrimRequest(
    ClipFile Clip,
    double KeepStartSeconds,
    double KeepEndSeconds,
    double? RemoveMiddleStartSeconds = null,
    double? RemoveMiddleEndSeconds = null);
