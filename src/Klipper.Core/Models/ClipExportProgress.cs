namespace Klipper.Core.Models;

public sealed record ClipExportProgress(
    string Phase,
    string Message,
    int Percent,
    int Completed,
    int Total);
