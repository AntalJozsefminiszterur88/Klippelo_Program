namespace Klipper.Core.Models;

public sealed record ClipUploadProgress(
    string Phase,
    string Message,
    long UploadedBytes,
    long TotalBytes,
    int CompletedFiles,
    int TotalFiles);
