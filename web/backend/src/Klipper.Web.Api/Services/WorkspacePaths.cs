using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

internal static class WorkspacePaths
{
    public const string AllFoldersToken = "__all__";

    public static string ResolveAbsoluteFolderPath(string sourceRootPath, string? folderRelativePath)
    {
        if (string.IsNullOrWhiteSpace(folderRelativePath))
        {
            return sourceRootPath;
        }

        if (string.Equals(folderRelativePath.Trim(), AllFoldersToken, StringComparison.OrdinalIgnoreCase))
        {
            return sourceRootPath;
        }

        var normalizedRelativePath = folderRelativePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Trim(Path.DirectorySeparatorChar);

        return Path.GetFullPath(Path.Combine(sourceRootPath, normalizedRelativePath));
    }

    public static string NormalizeDirectoryRelativePath(string relativePath)
    {
        return relativePath is "."
            ? string.Empty
            : relativePath.Replace('\\', '/');
    }

    public static string BuildRenamedFileName(string requestedName, string currentFileName)
    {
        var extension = Path.GetExtension(currentFileName);
        var requested = requestedName.Trim();
        var requestedWithoutExtension = requested.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(requested)
            : requested;

        var invalidCharacters = Path.GetInvalidFileNameChars()
            .Concat(['/', '\\'])
            .ToHashSet();

        var sanitizedBaseName = new string(
            requestedWithoutExtension
                .Where(character => !invalidCharacters.Contains(character))
                .ToArray())
            .Trim();

        if (string.IsNullOrWhiteSpace(sanitizedBaseName))
        {
            throw new InvalidOperationException("Az új fájlnév nem lehet üres.");
        }

        return $"{sanitizedBaseName}{extension}";
    }

    public static string? GetParentRelativePath(string currentFolderRelativePath)
    {
        if (string.IsNullOrWhiteSpace(currentFolderRelativePath))
        {
            return null;
        }

        var normalized = currentFolderRelativePath.TrimEnd('/');
        var separatorIndex = normalized.LastIndexOf('/');
        return separatorIndex < 0
            ? string.Empty
            : normalized[..separatorIndex];
    }

    public static void EnsureSourceRootConfigured(AppSettings settings)
    {
        var label = ClipSourceModes.Normalize(settings.ClipSourceMode) switch
        {
            ClipSourceModes.Medal => "Medal",
            ClipSourceModes.BuiltIn => "klip",
            _ => "OBS",
        };
        var activeRoot = settings.GetActiveSourceRootPath();

        if (string.IsNullOrWhiteSpace(activeRoot))
        {
            throw new InvalidOperationException($"A(z) {label} forrásmappa még nincs beállítva.");
        }

        if (!Directory.Exists(activeRoot))
        {
            throw new DirectoryNotFoundException($"Nem található a(z) {label} forrásmappa: {activeRoot}");
        }
    }

    public static bool IsSamePath(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
    }

    public static bool RequiresCaseOnlyRename(string currentPath, string targetPath)
    {
        return OperatingSystem.IsWindows()
            && string.Equals(currentPath, targetPath, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(currentPath, targetPath, StringComparison.Ordinal);
    }

    public static string GetContentType(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".mp4" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".mov" => "video/quicktime",
            ".webm" => "video/webm",
            ".flv" => "video/x-flv",
            ".ts" => "video/mp2t",
            ".m4v" => "video/x-m4v",
            _ => "application/octet-stream"
        };
    }
}
