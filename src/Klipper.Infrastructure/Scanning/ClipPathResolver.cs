namespace Klipper.Infrastructure.Scanning;

internal static class ClipPathResolver
{
    public static string ResolveFile(string rootPath, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidOperationException("A klip relatív útvonala érvénytelen.");

        var logicalRoot = Path.GetFullPath(rootPath);
        var root = ResolveLinks(logicalRoot);
        var candidate = Path.GetFullPath(Path.Combine(logicalRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        EnsureContained(logicalRoot, candidate);
        var resolved = ResolveLinks(candidate);
        EnsureContained(root, resolved);
        return candidate;
    }

    private static void EnsureContained(string root, string path)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("A klip nincs az OBS gyökéren belül.");
    }

    private static string ResolveLinks(string path)
    {
        var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null)
                current = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName
                    ?? throw new InvalidOperationException("A klip útvonalában hibás szimbolikus link található.");
        }
        return current;
    }
}
