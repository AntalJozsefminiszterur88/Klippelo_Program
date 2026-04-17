using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.Settings;

public sealed class JsonClipAnnotationStore(AppDataPaths appDataPaths) : IClipAnnotationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public async Task<IReadOnlyDictionary<string, ClipAnnotation>> LoadAsync(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        var filePath = appDataPaths.GetAnnotationFilePath(rootPath);
        if (!File.Exists(filePath))
        {
            return new Dictionary<string, ClipAnnotation>(StringComparer.OrdinalIgnoreCase);
        }

        await using var stream = File.OpenRead(filePath);
        var annotations = await JsonSerializer.DeserializeAsync<List<ClipAnnotation>>(stream, JsonOptions, cancellationToken)
            ?? [];

        return annotations.ToDictionary(
            annotation => annotation.ClipRelativePath,
            annotation => annotation,
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task SaveAsync(
        string rootPath,
        ClipAnnotation annotation,
        CancellationToken cancellationToken = default)
    {
        var annotations = new Dictionary<string, ClipAnnotation>(
            await LoadAsync(rootPath, cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        annotations[annotation.ClipRelativePath] = annotation;
        await PersistAsync(rootPath, annotations.Values.ToList(), cancellationToken);
    }

    public async Task DeleteAsync(
        string rootPath,
        string clipRelativePath,
        CancellationToken cancellationToken = default)
    {
        var annotations = new Dictionary<string, ClipAnnotation>(
            await LoadAsync(rootPath, cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        if (!annotations.Remove(clipRelativePath))
        {
            return;
        }

        await PersistAsync(rootPath, annotations.Values.ToList(), cancellationToken);
    }

    private async Task PersistAsync(
        string rootPath,
        List<ClipAnnotation> annotations,
        CancellationToken cancellationToken)
    {
        var filePath = appDataPaths.GetAnnotationFilePath(rootPath);
        await using var stream = File.Create(filePath);
        await JsonSerializer.SerializeAsync(stream, annotations, JsonOptions, cancellationToken);
    }
}
