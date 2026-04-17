using Klipper.Core.Abstractions;
using Klipper.Core.Models;

namespace Klipper.Infrastructure.Scanning;

public sealed class FileSystemClipBrowserService : IClipBrowserService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4",
        ".mkv",
        ".mov",
        ".webm",
        ".flv",
        ".ts",
        ".m4v"
    };

    public Task<ClipDirectorySnapshot> GetDirectorySnapshotAsync(
        string rootPath,
        string? currentPath = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedRoot = NormalizeExistingDirectory(rootPath);
        var normalizedCurrent = string.IsNullOrWhiteSpace(currentPath)
            ? normalizedRoot
            : NormalizeExistingDirectory(currentPath);

        EnsureInsideRoot(normalizedRoot, normalizedCurrent);

        var folders = Directory.EnumerateDirectories(normalizedCurrent)
            .Select(path => new DirectoryInfo(path))
            .OrderBy(directory => directory.Name, StringComparer.OrdinalIgnoreCase)
            .Select(directory => new FolderEntry(
                Name: directory.Name,
                FullPath: directory.FullName,
                RelativePath: NormalizeRelativePath(Path.GetRelativePath(normalizedRoot, directory.FullName))))
            .ToList();

        var clips = Directory.EnumerateFiles(normalizedCurrent, "*", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .Where(file => SupportedExtensions.Contains(file.Extension))
            .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Select(file => new ClipFile(
                RootPath: normalizedRoot,
                FullPath: file.FullName,
                RelativePath: NormalizeRelativePath(Path.GetRelativePath(normalizedRoot, file.FullName)),
                DirectoryRelativePath: NormalizeDirectoryRelativePath(
                    Path.GetRelativePath(normalizedRoot, file.DirectoryName ?? normalizedRoot)),
                FileName: file.Name,
                Extension: file.Extension,
                SizeBytes: file.Length,
                ModifiedAtUtc: new DateTimeOffset(file.LastWriteTimeUtc)))
            .ToList();

        var snapshot = new ClipDirectorySnapshot(
            RootPath: normalizedRoot,
            CurrentPath: normalizedCurrent,
            Folders: folders,
            Clips: clips);

        return Task.FromResult(snapshot);
    }

    public Task<IReadOnlyList<ClipFile>> GetAllClipsAsync(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedRoot = NormalizeExistingDirectory(rootPath);

        var clips = Directory.EnumerateFiles(normalizedRoot, "*", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .Where(file => SupportedExtensions.Contains(file.Extension))
            .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(file => new ClipFile(
                RootPath: normalizedRoot,
                FullPath: file.FullName,
                RelativePath: NormalizeRelativePath(Path.GetRelativePath(normalizedRoot, file.FullName)),
                DirectoryRelativePath: NormalizeDirectoryRelativePath(
                    Path.GetRelativePath(normalizedRoot, file.DirectoryName ?? normalizedRoot)),
                FileName: file.Name,
                Extension: file.Extension,
                SizeBytes: file.Length,
                ModifiedAtUtc: new DateTimeOffset(file.LastWriteTimeUtc)))
            .ToList();

        return Task.FromResult<IReadOnlyList<ClipFile>>(clips);
    }

    private static string NormalizeExistingDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new DirectoryNotFoundException("A mappa eleresi utja ures.");
        }

        var normalized = Path.GetFullPath(path);
        if (!Directory.Exists(normalized))
        {
            throw new DirectoryNotFoundException($"Nem talalhato a mappa: {normalized}");
        }

        return normalized;
    }

    private static void EnsureInsideRoot(string rootPath, string currentPath)
    {
        var rootUri = new Uri(AppendDirectorySeparator(rootPath));
        var currentUri = new Uri(AppendDirectorySeparator(currentPath));
        if (!rootUri.IsBaseOf(currentUri))
        {
            throw new InvalidOperationException("A jelenlegi mappa nincs az OBS gyokeren belul.");
        }
    }

    private static string AppendDirectorySeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : $"{path}{Path.DirectorySeparatorChar}";
    }

    private static string NormalizeRelativePath(string relativePath)
    {
        return relativePath.Replace('\\', '/');
    }

    private static string NormalizeDirectoryRelativePath(string relativePath)
    {
        return relativePath is "." ? string.Empty : NormalizeRelativePath(relativePath);
    }
}
