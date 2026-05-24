namespace Klipper.Core.Models;

public sealed record ClipExportRequest(
    string SourceRootPath,
    string ExportRootPath,
    string ServerUrl,
    IReadOnlyList<NamedClip> Clips,
    bool SkipServerUploadedCheck = false);
