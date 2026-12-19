using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

public sealed class ClipMetadataSyncService(
    IAppSettingsStore settingsStore,
    IClipBrowserService clipBrowserService,
    IClipAnnotationStore annotationStore,
    IHashService hashService,
    IServerHashService serverHashService,
    ClipCatalog catalog,
    SourceRootChangeMonitor changeMonitor)
{
    public async Task SyncMetadataAsync(CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.ServerUrl))
        {
            return;
        }

        var activeRoot = settings.GetActiveSourceRootPath();
        var allClips = await clipBrowserService.GetAllClipsAsync(activeRoot, cancellationToken);
        var remoteMetadata = await serverHashService.GetUploadedMetadataAsync(settings.ServerUrl, cancellationToken);
        var annotations = await catalog.LoadExistingAnnotationsAsync(activeRoot, allClips, cancellationToken);

        foreach (var clip in allClips)
        {
            // Only sync if no custom name or it matches the default name
            var hasAnnotation = annotations.TryGetValue(clip.RelativePath, out var annotation);
            var isUnnamed = !hasAnnotation || string.IsNullOrWhiteSpace(annotation!.CustomName) || annotation.CustomName == clip.DefaultDisplayName;

            if (!isUnnamed)
            {
                continue;
            }

            var hash = await hashService.ComputeHashAsync(clip.FullPath, cancellationToken);
            if (hash != null && remoteMetadata.TryGetValue(hash, out var metadata))
            {
                int? uploaderTagId = null;
                int? subjectTagId = null;

                foreach (var tag in metadata.Tags)
                {
                    if (HungarianNames.Contains(tag.Name))
                    {
                        uploaderTagId = tag.Id;
                    }
                    else
                    {
                        subjectTagId = tag.Id;
                    }
                }

                var newAnnotation = new ClipAnnotation(
                    clip.RelativePath,
                    metadata.Name,
                    DateTimeOffset.UtcNow,
                    uploaderTagId,
                    subjectTagId);

                await annotationStore.SaveAsync(activeRoot, newAnnotation, cancellationToken);
            }
        }

        changeMonitor.MarkChanged("metadata-synced");
    }

    private static readonly HashSet<string> HungarianNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Balázs", "Dávid", "Bence", "Máté", "Gergő", "Tamás", "Péter", "László", "Zoltán", "András", "Gábor", "Attila", "József", "János", "Csaba", "István", "Sándor", "Zsolt", "Bálint", "Márk", "Kristóf", "Norbert", "Levente", "Ádám", "Roland", "Richárd", "Patrik", "Krisztián", "Milán", "Kornél", "Dániel"
    };
}
