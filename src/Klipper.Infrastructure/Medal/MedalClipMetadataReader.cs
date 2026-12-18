using System.Text.Json;

namespace Klipper.Infrastructure.Medal;

public sealed class MedalClipMetadataReader
{
    private readonly object cacheGate = new();
    private string? cachedPath;
    private DateTime cachedWriteTimeUtc;
    private IReadOnlyDictionary<string, string> cachedTitles =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyDictionary<string, string>> ReadTitlesAsync(
        string? explicitJsonPath,
        CancellationToken cancellationToken = default)
    {
        var resolvedPath = ResolveClipsJsonPath(explicitJsonPath);
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        DateTime lastWriteUtc;
        try
        {
            lastWriteUtc = File.GetLastWriteTimeUtc(resolvedPath);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        lock (cacheGate)
        {
            if (string.Equals(cachedPath, resolvedPath, StringComparison.OrdinalIgnoreCase)
                && cachedWriteTimeUtc == lastWriteUtc)
            {
                return cachedTitles;
            }
        }

        try
        {
            await using var stream = new FileStream(
                resolvedPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            var extracted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ExtractRecursive(document.RootElement, extracted);

            lock (cacheGate)
            {
                cachedPath = resolvedPath;
                cachedWriteTimeUtc = lastWriteUtc;
                cachedTitles = extracted;
            }

            return extracted;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static string? ResolveClipsJsonPath(string? explicitJsonPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitJsonPath))
        {
            return Path.GetFullPath(explicitJsonPath.Trim());
        }

        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
            {
                var candidate = Path.Combine(appData, "Medal", "store", "clips.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static void ExtractRecursive(JsonElement element, Dictionary<string, string> results)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                string? rawPath = null;
                string? title = null;

                if (TryGetString(element, "localContentUrl", out var localUrl)) rawPath = localUrl;
                else if (TryGetString(element, "FilePath", out var filePath)) rawPath = filePath;
                else if (TryGetString(element, "videoFile", out var videoFile)) rawPath = videoFile;

                if (TryGetString(element, "contentTitle", out var contentTitle)) title = contentTitle;
                else if (TryGetString(element, "GameTitle", out var gameTitle)) title = gameTitle;

                if (!string.IsNullOrWhiteSpace(rawPath) && !string.IsNullOrWhiteSpace(title))
                {
                    var normalizedPath = rawPath.Replace('\\', '/');
                    var fileName = Path.GetFileName(normalizedPath);
                    if (!string.IsNullOrWhiteSpace(fileName))
                    {
                        results[fileName] = title.Trim();
                    }
                }

                foreach (var property in element.EnumerateObject())
                {
                    ExtractRecursive(property.Value, results);
                }

                break;
            }
            case JsonValueKind.Array:
            {
                foreach (var item in element.EnumerateArray())
                {
                    ExtractRecursive(item, results);
                }

                break;
            }
        }
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string? value)
    {
        if (element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString();
            return !string.IsNullOrWhiteSpace(value);
        }

        value = null;
        return false;
    }
}
