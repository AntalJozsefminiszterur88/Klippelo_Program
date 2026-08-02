namespace Klipper.Core.Models;

public sealed record ClipAnnotation(
    string ClipRelativePath,
    string CustomName,
    DateTimeOffset UpdatedAtUtc,
    int? UploaderTagId = null,
    int? SubjectTagId = null);
