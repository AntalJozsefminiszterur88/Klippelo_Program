using System.Text.Json;
using System.Collections.Concurrent;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.Settings;

public sealed class JsonClipAnnotationStore(AppDataPaths appDataPaths) : IClipAnnotationStore
{
    // Protect the whole read/modify/write transaction, including across store instances.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public async Task<IReadOnlyDictionary<string, ClipAnnotation>> LoadAsync(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        var filePath = appDataPaths.GetAnnotationFilePath(rootPath);
        var annotations = await JsonFileStore.ReadAsync<List<ClipAnnotation>>(
                filePath,
                JsonOptions,
                cancellationToken)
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
        await MutateAsync(rootPath, annotations =>
        {
            annotations[annotation.ClipRelativePath] = annotation;
            return true;
        }, cancellationToken);
    }

    public async Task DeleteAsync(
        string rootPath,
        string clipRelativePath,
        CancellationToken cancellationToken = default)
    {
        await MutateAsync(rootPath, annotations => annotations.Remove(clipRelativePath), cancellationToken);
    }

    private async Task MutateAsync(string rootPath, Func<Dictionary<string, ClipAnnotation>, bool> mutate,
        CancellationToken cancellationToken)
    {
        var gate = Gates.GetOrAdd(appDataPaths.GetAnnotationFilePath(rootPath), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var annotations = new Dictionary<string, ClipAnnotation>(
                await LoadAsync(rootPath, cancellationToken), StringComparer.OrdinalIgnoreCase);
            if (mutate(annotations))
                await PersistAsync(rootPath, annotations.Values.ToList(), cancellationToken);
        }
        finally { gate.Release(); }
    }

    private async Task PersistAsync(
        string rootPath,
        List<ClipAnnotation> annotations,
        CancellationToken cancellationToken)
    {
        var filePath = appDataPaths.GetAnnotationFilePath(rootPath);
        await JsonFileStore.WriteAsync(
            filePath,
            annotations,
            JsonOptions,
            cancellationToken);
    }
}
