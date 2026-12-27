using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

public sealed class ClipExportWorkflow(
    IAppSettingsStore settingsStore,
    IClipBrowserService clipBrowserService,
    IClipExportService clipExportService,
    ClipCatalog catalog,
    SourceRootChangeMonitor changeMonitor,
    ServerTagService? serverTags = null)
{
    public async Task<ExportOperationDto> ExportNamedClipsAsync(
        bool forceLocalExport = false,
        int? uploaderTagId = null,
        int? subjectTagId = null,
        CancellationToken cancellationToken = default,
        IProgress<ClipExportProgress>? progress = null)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var requiresExportRoot = forceLocalExport || string.IsNullOrWhiteSpace(settings.ServerUrl);
        if (requiresExportRoot && string.IsNullOrWhiteSpace(settings.ExportRootPath))
        {
            throw new InvalidOperationException("Helyi exportáláshoz add meg az export mappát a Beállításokban.");
        }



        var activeRoot = settings.GetActiveSourceRootPath();
        var allClips = await clipBrowserService.GetAllClipsAsync(activeRoot, cancellationToken);
        var annotations = await catalog.LoadExistingAnnotationsAsync(activeRoot, allClips, cancellationToken);

        int? effectiveFallbackUploaderTagId = uploaderTagId;
        if (!forceLocalExport
            && !string.IsNullOrWhiteSpace(settings.ServerUrl)
            && !string.IsNullOrWhiteSpace(settings.ActiveUploaderProfile)
            && serverTags is not null)
        {
            var (profileTag, _) = await serverTags.EnsureTagAsync(
                settings.ServerUrl,
                settings.ActiveUploaderProfile,
                isUploader: true,
                cancellationToken);
            effectiveFallbackUploaderTagId ??= profileTag?.Id;
        }

        var namedClips = allClips
            .Where(clip => annotations.TryGetValue(clip.RelativePath, out var annotation)
                && !string.IsNullOrWhiteSpace(annotation.CustomName))
            .Select(clip => new NamedClip(
                clip,
                annotations[clip.RelativePath].CustomName,
                annotations[clip.RelativePath].UploaderTagId ?? effectiveFallbackUploaderTagId,
                annotations[clip.RelativePath].SubjectTagId))
            .ToList();

        if (namedClips.Count == 0)
        {
            progress?.Report(new ClipExportProgress(
                "completed", "Nincs renderelhető, elnevezett klip.", 100, 0, 0));
            return new ExportOperationDto(
                RequestedCount: 0,
                ExportedCount: 0,
                AlreadyUploadedCount: 0,
                FailedCount: 0,
                FinalExportRootPath: settings.ExportRootPath,
                Messages: ["Nincs renderelhető, elnevezett klip."]);
        }

        var request = new ClipExportRequest(
            SourceRootPath: activeRoot,
            ExportRootPath: settings.ExportRootPath,
            ServerUrl: settings.ServerUrl,
            Clips: namedClips,
            SkipServerUploadedCheck: forceLocalExport || string.IsNullOrWhiteSpace(settings.ServerUrl));

        var result = await clipExportService.ExportAsync(request, cancellationToken, progress);
        changeMonitor.MarkChanged("export-completed");

        return new ExportOperationDto(
            result.RequestedCount,
            result.ExportedCount,
            result.AlreadyUploadedCount,
            result.FailedCount,
            result.FinalExportRootPath,
            result.Messages,
            result.UploadedCount);
    }
}
