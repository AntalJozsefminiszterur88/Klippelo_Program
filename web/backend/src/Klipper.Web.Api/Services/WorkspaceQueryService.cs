using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Medal;
using Klipper.Infrastructure.Network;
using Klipper.Infrastructure.Settings;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

public sealed class WorkspaceQueryService(
    IAppSettingsStore settingsStore,
    IClipBrowserService clipBrowserService,
    ClipCatalog catalog,
    SourceRootChangeMonitor changeMonitor,
    ClipSubjectLearningStore? subjectLearning = null,
    ObsClipSorterHostedService? obsSorter = null,
    MedalClipMetadataReader? medalMetadata = null,
    KlipperApiAuth? apiAuth = null,
    BuiltInCaptureHostedService? builtInCapture = null,
    TrimUndoStore? trimUndo = null)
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
        var existingSettings = await settingsStore.LoadAsync(cancellationToken);
        var mode = ClipSourceModes.Normalize(request.ClipSourceMode);
        var obsOutputPath = request.ObsOutputPath?.Trim() ?? string.Empty;
        var sourceRootPath = request.SourceRootPath.Trim();
        var medalSourceRootPath = request.MedalSourceRootPath?.Trim() ?? string.Empty;

        if (string.Equals(mode, ClipSourceModes.Obs, StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(sourceRootPath)
            && !string.IsNullOrWhiteSpace(obsOutputPath))
        {
            sourceRootPath = obsOutputPath;
        }

        var normalizedSettings = new AppSettings(
            SourceRootPath: sourceRootPath,
            ExportRootPath: request.ExportRootPath.Trim(),
            ServerUrl: string.IsNullOrWhiteSpace(request.ServerUrl)
                ? AppSettings.DefaultServerUrl
                : request.ServerUrl.Trim(),
            ClipSourceMode: mode,
            ObsOutputPath: obsOutputPath,
            KeepRunningInBackgroundWhenObs: request.KeepRunningInBackgroundWhenObs ?? true,
            MedalClipsJsonPath: request.MedalClipsJsonPath?.Trim() ?? string.Empty,
            MedalSourceRootPath: medalSourceRootPath,
            ActiveUploaderProfile: request.ActiveUploaderProfile ?? existingSettings.ActiveUploaderProfile,
            UploaderProfiles: request.UploaderProfiles ?? existingSettings.UploaderProfiles,
            BuiltInCapture: request.BuiltInCapture ?? existingSettings.BuiltInCapture).Normalized();

        if (apiAuth is not null)
        {
            if (request.ClearApiSecret == true)
            {
                apiAuth.SaveSecret(null);
            }
            else if (!string.IsNullOrWhiteSpace(request.ApiSecret))
            {
                apiAuth.SaveSecret(request.ApiSecret);
            }
        }

        await settingsStore.SaveAsync(normalizedSettings, cancellationToken);
        await changeMonitor.ConfigureAsync(normalizedSettings.GetActiveSourceRootPath(), cancellationToken);
        if (obsSorter is not null)
        {
            await obsSorter.ReloadSettingsAsync(normalizedSettings, cancellationToken);
        }

        if (builtInCapture is not null)
        {
            // A rögzítő az új beállításokkal indul újra (vagy leáll, ha más módra váltottunk).
            await builtInCapture.ReloadSettingsAsync(normalizedSettings, cancellationToken);
        }

        return await BuildWorkspaceStateAsync(normalizedSettings, folderRelativePath: null, page: 1, pageSize: 42, cancellationToken);
    }

    private async Task<WorkspaceStateDto> BuildWorkspaceStateAsync(
        AppSettings settings,
        string? folderRelativePath,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var mode = ClipSourceModes.Normalize(settings.ClipSourceMode);
        var isMedal = string.Equals(mode, ClipSourceModes.Medal, StringComparison.Ordinal);
        var isBuiltIn = string.Equals(mode, ClipSourceModes.BuiltIn, StringComparison.Ordinal);
        var rootLabel = isMedal ? "Medal root" : isBuiltIn ? "Klip root" : "OBS root";
        var sourceLabel = isMedal ? "Medal" : isBuiltIn ? "klip" : "OBS";

        var settingsDto = new SettingsDto(
            SourceRootPath: settings.SourceRootPath,
            ExportRootPath: settings.ExportRootPath,
            ServerUrl: settings.ServerUrl,
            ClipSourceMode: mode,
            ObsOutputPath: settings.ObsOutputPath,
            KeepRunningInBackgroundWhenObs: settings.KeepRunningInBackgroundWhenObs,
            MedalClipsJsonPath: settings.MedalClipsJsonPath,
            MedalSourceRootPath: settings.MedalSourceRootPath,
            ActiveUploaderProfile: settings.ActiveUploaderProfile,
            UploaderProfiles: settings.UploaderProfiles,
            HasApiSecret: apiAuth?.HasSecret() ?? false,
            ApiSecretPreview: apiAuth?.GetMaskedPreview(),
            BuiltInCapture: settings.BuiltInCapture);

        var activeRoot = settings.GetActiveSourceRootPath();

        if (string.IsNullOrWhiteSpace(activeRoot))
        {
            return CreateEmptyState(
                settingsDto,
                rootLabel,
                $"A fogaskerékkel állítsd be a(z) {sourceLabel} mappákat, és indulhat a klipnézés.");
        }

        if (!Directory.Exists(activeRoot))
        {
            return CreateEmptyState(
                settingsDto,
                rootLabel,
                $"A(z) {sourceLabel} forrásmappa még nem érhető el.");
        }

        if (trimUndo is not null)
        {
            // A lejárt vágás előtti mentések takarítása (óránként legfeljebb egyszer fut).
            await trimUndo.PruneAsync(activeRoot, cancellationToken);
        }

        var allClips = await clipBrowserService.GetAllClipsAsync(activeRoot, cancellationToken);
        var annotations = await catalog.LoadExistingAnnotationsAsync(activeRoot, allClips, cancellationToken);
        var isAggregateView = string.Equals(
            folderRelativePath?.Trim(),
            AllFoldersToken,
            StringComparison.OrdinalIgnoreCase);

        var snapshot = await clipBrowserService.GetDirectorySnapshotAsync(
            activeRoot,
            isAggregateView
                ? activeRoot
                : ResolveAbsoluteFolderPath(activeRoot, folderRelativePath),
            cancellationToken);

        var orderedClips = (isAggregateView ? allClips : snapshot.Clips)
            .OrderByDescending(clip => clip.ModifiedAtUtc)
            .ThenByDescending(clip => clip.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var currentFolderRelativePath = isAggregateView
            ? AllFoldersToken
            : NormalizeDirectoryRelativePath(Path.GetRelativePath(activeRoot, snapshot.CurrentPath));

        var currentFolderLabel = isAggregateView
            ? "Összes"
            : string.IsNullOrWhiteSpace(currentFolderRelativePath)
                ? rootLabel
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
        var medalTitles = isMedal && medalMetadata is not null
            ? await medalMetadata.ReadTitlesAsync(settings.MedalClipsJsonPath, cancellationToken)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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
            CanExportNamedClips: (!string.IsNullOrWhiteSpace(settings.ExportRootPath)
                || !string.IsNullOrWhiteSpace(settings.ServerUrl))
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
                    var defaultDisplayName = medalTitles.TryGetValue(clip.FileName, out var medalTitle)
                        ? medalTitle
                        : clip.DefaultDisplayName;

                    return new ClipItemDto(
                        RelativePath: clip.RelativePath,
                        FileName: clip.FileName,
                        DefaultDisplayName: defaultDisplayName,
                        DisplayName: string.IsNullOrWhiteSpace(assignedName)
                            ? defaultDisplayName
                            : assignedName,
                        AssignedName: assignedName,
                        DirectoryRelativePath: string.IsNullOrWhiteSpace(clip.DirectoryRelativePath)
                            ? rootLabel
                            : clip.DirectoryRelativePath,
                        SizeBytes: clip.SizeBytes,
                        ModifiedAtUtc: clip.ModifiedAtUtc,
                        StreamUrl: $"/api/media/clip?relativePath={Uri.EscapeDataString(clip.RelativePath)}&v={contentVersion}&preview=true",
                        ThumbnailUrl: $"/api/media/thumbnail?relativePath={Uri.EscapeDataString(clip.RelativePath)}&v={contentVersion}",
                        UploaderTagId: annotation?.UploaderTagId,
                        SubjectTagId: annotation?.SubjectTagId,
                        SuggestedSubjectTagId: suggestions.TryGetValue(clip.RelativePath, out var suggestedSubject)
                            ? suggestedSubject : null,
                        TrimOriginalDurationSeconds: trimUndo?.Find(activeRoot, clip.RelativePath)?.OriginalDurationSeconds);
                })
                .ToList());
    }

    private static WorkspaceStateDto CreateEmptyState(SettingsDto settings, string rootLabel, string statusMessage)
    {
        return new WorkspaceStateDto(
            Settings: settings,
            SourceRootAvailable: false,
            CurrentFolderRelativePath: string.Empty,
            CurrentFolderLabel: rootLabel,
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
