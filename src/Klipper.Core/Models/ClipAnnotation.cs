namespace Klipper.Core.Models;

public sealed record ClipAnnotation(
    string ClipRelativePath,
    string CustomName,
    DateTimeOffset UpdatedAtUtc);
