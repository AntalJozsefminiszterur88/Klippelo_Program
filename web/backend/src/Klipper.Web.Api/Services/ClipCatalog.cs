using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

public sealed class ClipCatalog(
    IAppSettingsStore settingsStore,
    IClipBrowserService clipBrowserService,
    IClipAnnotationStore annotationStore)
{
    public async Task<ClipFile> ResolveClipAsync(
        string relativePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidOperationException("A klip relatív útvonala kötelező.");
        }

        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        return await clipBrowserService.GetClipAsync(settings.GetActiveSourceRootPath(), relativePath, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, ClipAnnotation>> LoadExistingAnnotationsAsync(
        string sourceRootPath,
        IReadOnlyList<ClipFile> allClips,
        CancellationToken cancellationToken)
    {
        var loadedAnnotations = await annotationStore.LoadAsync(sourceRootPath, cancellationToken);
        var existingPaths = allClips
            .Select(clip => clip.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Missing clips may be in the trash. Preserve their metadata on disk,
        // but exclude it from the visible clips, ready count, and export queue.
        return loadedAnnotations
            .Where(item => existingPaths.Contains(item.Key))
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
    }
}
