using Klipper.Core.Abstractions;
using Klipper.Core.Models;

namespace Klipper.Infrastructure.Scanning;

public sealed class FileSystemClipBrowserService : IClipBrowserService
{
    private static readonly char[] DirectorySeparators =
    [
        Path.DirectorySeparatorChar,
        Path.AltDirectorySeparatorChar
    ];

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

    public Task<ClipFile> GetClipAsync(string rootPath, string relativePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = NormalizeExistingDirectory(rootPath);
        var path = ClipPathResolver.ResolveFile(root, relativePath.Trim());
        var file = new FileInfo(path);
        if (!file.Exists || !SupportedExtensions.Contains(file.Extension))
            throw new KeyNotFoundException($"A klip nem található: {relativePath}");
        return Task.FromResult(CreateClip(root, file));
    }

    private static ClipFile CreateClip(string root, FileInfo file) => new(
        root, file.FullName, NormalizeRelativePath(Path.GetRelativePath(root, file.FullName)),
        NormalizeDirectoryRelativePath(Path.GetRelativePath(root, file.DirectoryName ?? root)),
        file.Name, file.Extension, file.Length, new DateTimeOffset(file.LastWriteTimeUtc))
        { CreatedAtUtcTicks = file.CreationTimeUtc.Ticks };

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
            .Where(directory => !IsInternalFolderName(directory.Name))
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
            .Select(file => CreateClip(normalizedRoot, file))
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
            .Where(file => !IsInsideInternalFolder(normalizedRoot, file))
            .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(file => CreateClip(normalizedRoot, file))
            .ToList();

        return Task.FromResult<IReadOnlyList<ClipFile>>(clips);
    }

    // A program saját munkamappái (pl. a beépített rögzítő bejövő mappája) nem
    // részei a klipkönyvtárnak: a bennük lévő fájl még úton van a helyére.
    private static bool IsInternalFolderName(string name) =>
        name.StartsWith(".klipper-", StringComparison.OrdinalIgnoreCase);

    private static bool IsInsideInternalFolder(string root, FileInfo file)
    {
        var relative = Path.GetRelativePath(root, file.DirectoryName ?? root);
        if (relative is "." or "")
        {
            return false;
        }

        return relative
            .Split(DirectorySeparators, StringSplitOptions.RemoveEmptyEntries)
            .Any(IsInternalFolderName);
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
