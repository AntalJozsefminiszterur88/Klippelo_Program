namespace Klipper.Core.Models;

public sealed record ClipDirectorySnapshot(
    string RootPath,
    string CurrentPath,
    IReadOnlyList<FolderEntry> Folders,
    IReadOnlyList<ClipFile> Clips);
