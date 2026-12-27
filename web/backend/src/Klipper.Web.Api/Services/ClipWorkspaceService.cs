using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

public sealed class ClipWorkspaceService(
    WorkspaceQueryService queries,
    ClipEditingService editing,
    ClipExportWorkflow export,
    ClipMetadataSyncService metadata,
    ClipCatalog catalog,
    IClipThumbnailService thumbnailService)
{
    public const string AllFoldersToken = WorkspacePaths.AllFoldersToken;

    public Task<WorkspaceStateDto> GetWorkspaceStateAsync(string? folderRelativePath, int page = 1,
        int pageSize = 42, CancellationToken cancellationToken = default) =>
        queries.GetWorkspaceStateAsync(folderRelativePath, page, pageSize, cancellationToken);

    public Task<WorkspaceStateDto> UpdateSettingsAsync(UpdateSettingsRequest request,
        CancellationToken cancellationToken = default) => queries.UpdateSettingsAsync(request, cancellationToken);

    public Task SaveAnnotationAsync(SaveAnnotationRequest request, CancellationToken cancellationToken = default) =>
        editing.SaveAnnotationAsync(request, cancellationToken);

    public Task ClearAnnotationAsync(string relativePath, CancellationToken cancellationToken = default) =>
        editing.ClearAnnotationAsync(relativePath, cancellationToken);

    public Task<RenameClipResultDto> RenameClipAsync(RenameClipRequest request,
        CancellationToken cancellationToken = default) => editing.RenameClipAsync(request, cancellationToken);

    public Task DeleteClipAsync(string relativePath, CancellationToken cancellationToken = default) =>
        editing.DeleteClipAsync(relativePath, cancellationToken);

    public Task<TrimClipResultDto> TrimClipAsync(TrimClipRequest request,
        CancellationToken cancellationToken = default) => editing.TrimClipAsync(request, cancellationToken);

    public Task<RevertTrimResultDto> RevertTrimAsync(string relativePath,
        CancellationToken cancellationToken = default) => editing.RevertTrimAsync(relativePath, cancellationToken);

    public Task<ExportOperationDto> ExportNamedClipsAsync(bool forceLocalExport = false,
        int? uploaderTagId = null, int? subjectTagId = null, CancellationToken cancellationToken = default,
        IProgress<ClipExportProgress>? progress = null) =>
        export.ExportNamedClipsAsync(forceLocalExport, uploaderTagId, subjectTagId, cancellationToken, progress);

    public Task SyncMetadataAsync(CancellationToken cancellationToken = default) =>
        metadata.SyncMetadataAsync(cancellationToken);

    public async Task<(string FilePath, string ContentType)> ResolveClipStreamAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var clip = await catalog.ResolveClipAsync(relativePath, cancellationToken);
        var contentType = GetContentType(clip.Extension);
        return (clip.FullPath, contentType);
    }

    public async Task<string?> ResolveThumbnailPathAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var clip = await catalog.ResolveClipAsync(relativePath, cancellationToken);
        return await thumbnailService.GetThumbnailPathAsync(clip, cancellationToken);
    }
}
