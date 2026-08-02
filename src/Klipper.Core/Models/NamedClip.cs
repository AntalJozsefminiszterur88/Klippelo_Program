namespace Klipper.Core.Models;

public sealed record NamedClip(
    ClipFile Clip,
    string CustomName,
    int? UploaderTagId = null,
    int? SubjectTagId = null);
