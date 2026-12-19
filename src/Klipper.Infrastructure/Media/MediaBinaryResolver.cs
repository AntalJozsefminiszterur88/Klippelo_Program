using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.Media;

public static class MediaBinaryResolver
{
    public static string GetManagedFfmpegDirectory(AppDataPaths? appDataPaths = null)
    {
        var paths = appDataPaths ?? new AppDataPaths();
        return Path.Combine(paths.RootDirectory, "tools", "ffmpeg");
    }

    public static string? Resolve(string fileName, AppDataPaths? appDataPaths = null)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var trimmed = fileName.Trim();
        if (Path.IsPathRooted(trimmed)
            || trimmed.Contains(Path.DirectorySeparatorChar)
            || trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            return ResolveInDirectory(Path.GetDirectoryName(trimmed) ?? string.Empty, Path.GetFileName(trimmed));
        }

        var managedDir = GetManagedFfmpegDirectory(appDataPaths);
        foreach (var dir in GetSearchDirectories(managedDir))
        {
            var found = ResolveInDirectory(dir, trimmed);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public static string ResolveOrDefault(string fileName, AppDataPaths? appDataPaths = null) =>
        Resolve(fileName, appDataPaths) ?? fileName;

    public static bool AreFfmpegToolsAvailable(AppDataPaths? appDataPaths = null) =>
        Resolve("ffmpeg", appDataPaths) is not null && Resolve("ffprobe", appDataPaths) is not null;

    private static string? ResolveInDirectory(string directory, string fileName)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        foreach (var candidate in GetCandidateFileNames(fileName))
        {
            var fullPath = Path.Combine(directory, candidate);
            if (File.Exists(fullPath))
            {
                return fullPath;
            }
        }

        return null;
    }

    private static IEnumerable<string> GetCandidateFileNames(string fileName)
    {
        if (OperatingSystem.IsWindows() && !fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            yield return fileName + ".exe";
        }

        yield return fileName;
    }

    private static IEnumerable<string> GetSearchDirectories(string managedDir)
    {
        var seen = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var dir in EnumerateCandidateDirectories(managedDir))
        {
            if (string.IsNullOrWhiteSpace(dir) || !seen.Add(dir))
            {
                continue;
            }

            yield return dir;
        }
    }

    private static IEnumerable<string> EnumerateCandidateDirectories(string managedDir)
    {
        yield return managedDir;
        yield return Path.Combine(managedDir, "bin");

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                yield return entry.Trim('"');
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                var wingetRoot = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
                if (Directory.Exists(wingetRoot))
                {
                    foreach (var pkgDir in SafeEnumerateDirectories(wingetRoot, "Gyan.FFmpeg*"))
                    {
                        yield return pkgDir;
                        yield return Path.Combine(pkgDir, "bin");
                        foreach (var nestedDir in SafeEnumerateDirectories(pkgDir, "*"))
                        {
                            yield return nestedDir;
                            yield return Path.Combine(nestedDir, "bin");
                        }
                    }
                }
            }

            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                yield return Path.Combine(programFiles, "ffmpeg", "bin");
            }

            yield return @"C:\ffmpeg\bin";
        }
        else
        {
            yield return "/usr/local/bin";
            yield return "/usr/bin";
            yield return "/bin";
            yield return "/opt/homebrew/bin";
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root, string pattern)
    {
        try
        {
            return Directory.GetDirectories(root, pattern);
        }
        catch
        {
            return [];
        }
    }
}
