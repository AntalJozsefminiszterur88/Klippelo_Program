using Klipper.Core.Models;

namespace Klipper.Core.Abstractions;

public interface IClipBrowserService
{
    Task<ClipFile> GetClipAsync(string rootPath, string relativePath,
        CancellationToken cancellationToken = default);

    Task<ClipDirectorySnapshot> GetDirectorySnapshotAsync(
        string rootPath,
        string? currentPath = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ClipFile>> GetAllClipsAsync(
        string rootPath,
        CancellationToken cancellationToken = default);
}
