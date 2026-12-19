using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Settings;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

public sealed class ClipEditingService(
    IAppSettingsStore settingsStore,
    IClipAnnotationStore annotationStore,
    IClipTrimService clipTrimService,
    IClipTrashService clipTrashService,
    IHashService hashService,
    IClipThumbnailService thumbnailService,
    ClipCatalog catalog,
    SourceRootChangeMonitor changeMonitor,
    MergeUndoHistory? mergeHistory = null,
    ClipSubjectLearningStore? subjectLearning = null)
{
    public async Task SaveAnnotationAsync(
        SaveAnnotationRequest request,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);
        var trimmedName = request.CustomName.Trim();

        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            throw new InvalidOperationException("A klip neve nem lehet üres.");
        }

        var clip = await catalog.ResolveClipAsync(request.RelativePath, cancellationToken);

        var annotation = new ClipAnnotation(
            clip.RelativePath,
            trimmedName,
            DateTimeOffset.UtcNow,
            request.UploaderTagId,
            request.SubjectTagId);

        var activeRoot = settings.GetActiveSourceRootPath();
        await annotationStore.SaveAsync(activeRoot, annotation, cancellationToken);
        if (request.LearnSubject && subjectLearning is not null)
        {
            await subjectLearning.RecordCorrectionAsync(settings, clip, request.SubjectTagId);
        }

        changeMonitor.MarkChanged("annotation-saved");
    }

    public async Task ClearAnnotationAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var activeRoot = settings.GetActiveSourceRootPath();
        await annotationStore.DeleteAsync(activeRoot, relativePath.Trim(), cancellationToken);
        changeMonitor.MarkChanged("annotation-cleared");
    }

    public async Task<RenameClipResultDto> RenameClipAsync(
        RenameClipRequest request,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var activeRoot = settings.GetActiveSourceRootPath();
        var clip = await catalog.ResolveClipAsync(request.RelativePath, cancellationToken);
        var nextFileName = BuildRenamedFileName(request.NewFileName, clip.FileName);
        var targetPath = Path.Combine(Path.GetDirectoryName(clip.FullPath) ?? activeRoot, nextFileName);

        if (IsSamePath(clip.FullPath, targetPath))
        {
            return new RenameClipResultDto(
                OldRelativePath: clip.RelativePath,
                NewRelativePath: clip.RelativePath,
                NewFileName: clip.FileName);
        }

        if (File.Exists(targetPath) || ClipSubjectLearningStore.HasOrigin(targetPath))
        {
            throw new InvalidOperationException($"Már létezik egy klip ezzel a névvel: {nextFileName}");
        }

        if (RequiresCaseOnlyRename(clip.FullPath, targetPath))
        {
            var tempPath = Path.Combine(
                Path.GetDirectoryName(clip.FullPath) ?? activeRoot,
                $"{Guid.NewGuid():N}{clip.Extension}");

            File.Move(clip.FullPath, tempPath);
            File.Move(tempPath, targetPath);
        }
        else
        {
            File.Move(clip.FullPath, targetPath);
        }

        var newRelativePath = NormalizeDirectoryRelativePath(
            Path.GetRelativePath(activeRoot, targetPath));

        await MoveAnnotationAsync(activeRoot, clip.RelativePath, newRelativePath, cancellationToken);
        subjectLearning?.MoveOrigin(clip.FullPath, targetPath);
        mergeHistory?.RenameOutput(clip.FullPath, targetPath, newRelativePath);
        changeMonitor.MarkChanged("clip-renamed");

        return new RenameClipResultDto(
            OldRelativePath: clip.RelativePath,
            NewRelativePath: newRelativePath,
            NewFileName: nextFileName);
    }

    public async Task DeleteClipAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var clip = await catalog.ResolveClipAsync(relativePath, cancellationToken);

        if (File.Exists(clip.FullPath))
        {
            await clipTrashService.MoveToTrashAsync(clip.FullPath, cancellationToken);
        }

        // Keep the title and tags so restoring the clip from the trash restores them too.
        changeMonitor.MarkChanged("clip-deleted");
    }

    public async Task<TrimClipResultDto> TrimClipAsync(
        TrimClipRequest request,
        CancellationToken cancellationToken = default)
    {
        var clip = await catalog.ResolveClipAsync(request.RelativePath, cancellationToken);
        var result = await clipTrimService.TrimAsync(
            new ClipTrimRequest(
                clip,
                request.KeepStartSeconds,
                request.KeepEndSeconds,
                request.RemoveMiddleStartSeconds,
                request.RemoveMiddleEndSeconds),
            cancellationToken);

        changeMonitor.MarkContentChanged(clip.FullPath);
        await hashService.InvalidateAsync(clip.FullPath, CancellationToken.None);
        await thumbnailService.InvalidateAsync(clip, CancellationToken.None);
        return new TrimClipResultDto(
            clip.RelativePath,
            result.OriginalDurationSeconds,
            result.OutputDurationSeconds,
            result.OutputSizeBytes);
    }

    private async Task MoveAnnotationAsync(
        string sourceRootPath,
        string oldRelativePath,
        string newRelativePath,
        CancellationToken cancellationToken)
    {
        var annotations = await annotationStore.LoadAsync(sourceRootPath, cancellationToken);
        if (!annotations.TryGetValue(oldRelativePath, out var annotation))
        {
            return;
        }

        await annotationStore.DeleteAsync(sourceRootPath, oldRelativePath, cancellationToken);
        await annotationStore.SaveAsync(
            sourceRootPath,
            annotation with
            {
                ClipRelativePath = newRelativePath,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            },
            cancellationToken);
    }
}
