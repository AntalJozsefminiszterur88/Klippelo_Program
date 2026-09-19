namespace Klipper.Core.Models;

public sealed record ClipExportResult(
    int RequestedCount,
    int ExportedCount,
    int AlreadyUploadedCount,
    int FailedCount,
    string FinalExportRootPath,
    IReadOnlyList<string> Messages,
    int UploadedCount = 0);
