using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Klipper.Core.Models;
using Klipper.Infrastructure.Utilities;
using Microsoft.Extensions.Logging;

namespace Klipper.Infrastructure.Settings;

public sealed class ClipSubjectLearningStore(AppDataPaths paths, ILogger<ClipSubjectLearningStore> logger)
{
    private const int RequiredCorrections = 3;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim writeGate = new(1, 1);

    private sealed record ClipOrigin(string WindowKey, Guid ClipId);
    private sealed record Correction(Guid ClipId, int TagId);

    public async Task<IReadOnlyDictionary<string, int>> GetSuggestionsAsync(
        AppSettings settings, IReadOnlyList<ClipFile> clips, CancellationToken cancellationToken)
    {
        var suggestions = new Dictionary<string, int>();
        var corrections = await ReadCorrectionsAsync(settings, cancellationToken);
        var learnedSubjects = corrections
            .Where(item => item.Value.Count == RequiredCorrections && item.Value.All(vote => vote.TagId == item.Value[0].TagId))
            .ToDictionary(item => item.Key, item => item.Value[0].TagId);

        if (learnedSubjects.Count == 0)
        {
            return suggestions;
        }

        foreach (var clip in clips)
        {
            var origin = await ReadOriginAsync(clip.FullPath, cancellationToken);
            if (origin != null && learnedSubjects.TryGetValue(origin.WindowKey, out var tagId))
            {
                suggestions[clip.RelativePath] = tagId;
            }
        }

        return suggestions;
    }

    public async Task RecordCorrectionAsync(AppSettings settings, ClipFile clip, int? tagId)
    {
        var origin = await ReadOriginAsync(clip.FullPath, CancellationToken.None);
        if (origin is null)
        {
            return;
        }

        await writeGate.WaitAsync();
        try
        {
            var corrections = await ReadCorrectionsAsync(settings, CancellationToken.None);
            var history = corrections.GetValueOrDefault(origin.WindowKey) ?? [];
            history.RemoveAll(vote => vote.ClipId == origin.ClipId);
            if (tagId is > 0)
            {
                history.Insert(0, new Correction(origin.ClipId, tagId.Value));
            }

            corrections[origin.WindowKey] = history.Take(RequiredCorrections).ToList();
            var path = GetCorrectionsPath(settings);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await JsonFileStore.WriteAsync(path, corrections, JsonOptions, CancellationToken.None);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not record the subject correction for {ClipPath}", clip.RelativePath);
        }
        finally
        {
            writeGate.Release();
        }
    }

    public void MoveOrigin(string oldClipPath, string newClipPath)
    {
        var oldPath = GetOriginPath(oldClipPath);
        var newPath = GetOriginPath(newClipPath);
        try
        {
            if (File.Exists(oldPath))
            {
                File.Move(oldPath, newPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not carry the capture source forward for {ClipPath}", newClipPath);
        }
    }

    public static bool HasOrigin(string clipPath) => File.Exists(GetOriginPath(clipPath));

    private async Task<Dictionary<string, List<Correction>>> ReadCorrectionsAsync(
        AppSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            return await JsonFileStore.ReadAsync<Dictionary<string, List<Correction>>>(
                GetCorrectionsPath(settings), JsonOptions, cancellationToken) ?? [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(error, "Could not read the learned subject corrections");
            return [];
        }
    }

    private async Task<ClipOrigin?> ReadOriginAsync(string clipPath, CancellationToken cancellationToken)
    {
        try
        {
            var origin = await JsonFileStore.ReadAsync<ClipOrigin>(GetOriginPath(clipPath), JsonOptions, cancellationToken);
            return origin is { WindowKey.Length: 64 } && origin.ClipId != Guid.Empty ? origin : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(error, "Could not read the capture source for {ClipPath}", clipPath);
            return null;
        }
    }

    private string GetCorrectionsPath(AppSettings settings)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.GetActiveSourceRootPath()));
        if (OperatingSystem.IsWindows())
        {
            root = root.ToUpperInvariant();
        }

        var scope = $"{root}\0{settings.ServerUrl.TrimEnd('/')}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        return Path.Combine(paths.RootDirectory, "subject-learning", $"{hash}.json");
    }

    private static string GetOriginPath(string clipPath) =>
        Path.Combine(Path.GetDirectoryName(clipPath)!, $".{Path.GetFileName(clipPath)}.klipper-origin.json");
}
