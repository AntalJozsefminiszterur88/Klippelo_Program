using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Settings;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

public sealed class WorkspaceQueryService(
    IAppSettingsStore settingsStore,
    IClipBrowserService clipBrowserService,
    ClipCatalog catalog,
    SourceRootChangeMonitor changeMonitor,
    ClipSubjectLearningStore? subjectLearning = null)
{
    public async Task<WorkspaceStateDto> GetWorkspaceStateAsync(
        string? folderRelativePath,
        int page = 1,
        int pageSize = 42,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        return await BuildWorkspaceStateAsync(settings, folderRelativePath, page, pageSize, cancellationToken);
    }

    public async Task<WorkspaceStateDto> UpdateSettingsAsync(
        UpdateSettingsRequest request,
        CancellationToken cancellationToken = default)
    {
        var normalizedSettings = new AppSettings(
            request.SourceRootPath.Trim(),
            request.ExportRootPath.Trim(),
            string.IsNullOrWhiteSpace(request.ServerUrl)
                ? AppSettings.Empty.ServerUrl
                : request.ServerUrl.Trim());

        await settingsStore.SaveAsync(normalizedSettings, cancellationToken);
        await changeMonitor.ConfigureAsync(normalizedSettings.SourceRootPath, cancellationToken);

        return await BuildWorkspaceStateAsync(normalizedSettings, folderRelativePath: null, page: 1, pageSize: 42, cancellationToken);
    }

    private async Task<WorkspaceStateDto> BuildWorkspaceStateAsync(
        AppSettings settings,
        string? folderRelativePath,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var settingsDto = new SettingsDto(
            settings.SourceRootPath,
            settings.ExportRootPath,
            settings.ServerUrl);

        if (string.IsNullOrWhiteSpace(settings.SourceRootPath))
        {
            return CreateEmptyState(
                settingsDto,
                "A fogaskerékkel állítsd be az OBS mappákat, és indulhat a klipnézés.");
        }

        if (!Directory.Exists(settings.SourceRootPath))
        {
            return CreateEmptyState(
                settingsDto,
                "Az OBS forrásmappa még nem érhető el.");
        }

        var allClips = await clipBrowserService.GetAllClipsAsync(settings.SourceRootPath, cancellationToken);
        var annotations = await catalog.LoadExistingAnnotationsAsync(settings.SourceRootPath, allClips, cancellationToken);
        var isAggregateView = string.Equals(
            folderRelativePath?.Trim(),
            AllFoldersToken,
            StringComparison.OrdinalIgnoreCase);

        var snapshot = await clipBrowserService.GetDirectorySnapshotAsync(
            settings.SourceRootPath,
            isAggregateView
                ? settings.SourceRootPath
                : ResolveAbsoluteFolderPath(settings.SourceRootPath, folderRelativePath),
            cancellationToken);

        var orderedClips = (isAggregateView ? allClips : snapshot.Clips)
            .OrderByDescending(clip => clip.ModifiedAtUtc)
            .ThenByDescending(clip => clip.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var currentFolderRelativePath = isAggregateView
            ? AllFoldersToken
            : NormalizeDirectoryRelativePath(Path.GetRelativePath(settings.SourceRootPath, snapshot.CurrentPath));

        var currentFolderLabel = isAggregateView
            ? "Összes"
            : string.IsNullOrWhiteSpace(currentFolderRelativePath)
                ? "OBS root"
                : currentFolderRelativePath;

        var parentFolderRelativePath = isAggregateView
            ? null
            : GetParentRelativePath(currentFolderRelativePath);
        var readyClipCount = annotations.Values.Count(annotation => !string.IsNullOrWhiteSpace(annotation.CustomName));
        var safePageSize = Math.Max(1, pageSize);
        var maxPage = Math.Max(1, (int)Math.Ceiling(orderedClips.Count / (double)safePageSize));
        var effectivePage = Math.Clamp(page, 1, maxPage);
        var pageClips = orderedClips.Skip((effectivePage - 1) * safePageSize).Take(safePageSize).ToList();
        var suggestions = subjectLearning is null
            ? new Dictionary<string, int>()
            : await subjectLearning.GetSuggestionsAsync(settings, pageClips, cancellationToken);

        return new WorkspaceStateDto(
            Settings: settingsDto,
            SourceRootAvailable: true,
            CurrentFolderRelativePath: currentFolderRelativePath,
            CurrentFolderLabel: currentFolderLabel,
            ParentFolderRelativePath: parentFolderRelativePath,
            CanNavigateUp: !isAggregateView
                && (!string.IsNullOrWhiteSpace(parentFolderRelativePath) || !string.IsNullOrWhiteSpace(currentFolderRelativePath)),
            ReadyClipCount: readyClipCount,
            ReadyClipLabel: $"{readyClipCount} klip készen áll renderelésre",
            CanExportNamedClips: !string.IsNullOrWhiteSpace(settings.ExportRootPath)
                && readyClipCount > 0,
            StatusMessage: orderedClips.Count == 0
                ? "Ebben a mappában nincs megjeleníthető klip."
                : isAggregateView
                    ? $"{orderedClips.Count} klip betöltve az összes nézetben, időrendi sorrendben."
                    : $"{orderedClips.Count} klip betöltve időrendi nézetben.",
            Folders: snapshot.Folders
                .Select(folder => new FolderItemDto(
                    folder.Name,
                    NormalizeDirectoryRelativePath(folder.RelativePath)))
                .ToList(),
            TotalClipsInFolder: orderedClips.Count,
            Page: effectivePage,
            PageSize: safePageSize,
            Clips: pageClips
                .Select(clip =>
                {
                    annotations.TryGetValue(clip.RelativePath, out var annotation);
                    var assignedName = annotation?.CustomName;
                    var contentVersion = changeMonitor.GetContentVersion(clip);

                    return new ClipItemDto(
                        RelativePath: clip.RelativePath,
                        FileName: clip.FileName,
                        DefaultDisplayName: clip.DefaultDisplayName,
                        DisplayName: string.IsNullOrWhiteSpace(assignedName)
                            ? clip.DefaultDisplayName
                            : assignedName,
                        AssignedName: assignedName,
                        DirectoryRelativePath: string.IsNullOrWhiteSpace(clip.DirectoryRelativePath)
                            ? "OBS root"
                            : clip.DirectoryRelativePath,
                        SizeBytes: clip.SizeBytes,
                        ModifiedAtUtc: clip.ModifiedAtUtc,
                        StreamUrl: $"/api/media/clip?relativePath={Uri.EscapeDataString(clip.RelativePath)}&v={contentVersion}&preview=true",
                        ThumbnailUrl: $"/api/media/thumbnail?relativePath={Uri.EscapeDataString(clip.RelativePath)}&v={contentVersion}",
                        UploaderTagId: annotation?.UploaderTagId,
                        SubjectTagId: annotation?.SubjectTagId,
                        SuggestedSubjectTagId: suggestions.TryGetValue(clip.RelativePath, out var suggestedSubject)
                            ? suggestedSubject : null);
                })
                .ToList());
    }

    private static WorkspaceStateDto CreateEmptyState(SettingsDto settings, string statusMessage)
    {
        return new WorkspaceStateDto(
            Settings: settings,
            SourceRootAvailable: false,
            CurrentFolderRelativePath: string.Empty,
            CurrentFolderLabel: "OBS root",
            ParentFolderRelativePath: null,
            CanNavigateUp: false,
            ReadyClipCount: 0,
            ReadyClipLabel: "0 klip készen áll renderelésre",
            CanExportNamedClips: false,
            StatusMessage: statusMessage,
            Folders: [],
            Clips: [],
            TotalClipsInFolder: 0,
            Page: 1,
            PageSize: 42);
    }
}
