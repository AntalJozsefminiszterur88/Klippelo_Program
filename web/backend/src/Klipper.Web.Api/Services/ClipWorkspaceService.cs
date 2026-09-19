using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;

namespace Klipper.Web.Api.Services;

public sealed class ClipWorkspaceService(
    IAppSettingsStore settingsStore,
    IClipBrowserService clipBrowserService,
    IClipAnnotationStore annotationStore,
    IClipExportService clipExportService,
    IClipTrimService clipTrimService,
    IClipThumbnailService thumbnailService,
    IHashService hashService,
    IServerHashService serverHashService,
    SourceRootChangeMonitor changeMonitor)
{
    public const string AllFoldersToken = "__all__";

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

        _ = await ResolveClipAsync(request.RelativePath, cancellationToken);

        var annotation = new ClipAnnotation(
            request.RelativePath.Trim(),
            trimmedName,
            DateTimeOffset.UtcNow,
            request.UploaderTagId,
            request.SubjectTagId);

        await annotationStore.SaveAsync(settings.SourceRootPath, annotation, cancellationToken);
        changeMonitor.MarkChanged("annotation-saved");
    }

    public async Task ClearAnnotationAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        await annotationStore.DeleteAsync(settings.SourceRootPath, relativePath.Trim(), cancellationToken);
        changeMonitor.MarkChanged("annotation-cleared");
    }

    public async Task<RenameClipResultDto> RenameClipAsync(
        RenameClipRequest request,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var clip = await ResolveClipAsync(request.RelativePath, cancellationToken);
        var nextFileName = BuildRenamedFileName(request.NewFileName, clip.FileName);
        var targetPath = Path.Combine(Path.GetDirectoryName(clip.FullPath) ?? settings.SourceRootPath, nextFileName);

        if (IsSamePath(clip.FullPath, targetPath))
        {
            return new RenameClipResultDto(
                OldRelativePath: clip.RelativePath,
                NewRelativePath: clip.RelativePath,
                NewFileName: clip.FileName);
        }

        if (File.Exists(targetPath))
        {
            throw new InvalidOperationException($"Már létezik egy klip ezzel a névvel: {nextFileName}");
        }

        if (RequiresCaseOnlyRename(clip.FullPath, targetPath))
        {
            var tempPath = Path.Combine(
                Path.GetDirectoryName(clip.FullPath) ?? settings.SourceRootPath,
                $"{Guid.NewGuid():N}{clip.Extension}");

            File.Move(clip.FullPath, tempPath);
            File.Move(tempPath, targetPath);
        }
        else
        {
            File.Move(clip.FullPath, targetPath);
        }

        var newRelativePath = NormalizeDirectoryRelativePath(
            Path.GetRelativePath(settings.SourceRootPath, targetPath));

        await MoveAnnotationAsync(settings.SourceRootPath, clip.RelativePath, newRelativePath, cancellationToken);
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

        var clip = await ResolveClipAsync(relativePath, cancellationToken);

        if (File.Exists(clip.FullPath))
        {
            File.Delete(clip.FullPath);
        }

        await annotationStore.DeleteAsync(settings.SourceRootPath, clip.RelativePath, cancellationToken);
        changeMonitor.MarkChanged("clip-deleted");
    }

    public async Task<TrimClipResultDto> TrimClipAsync(
        TrimClipRequest request,
        CancellationToken cancellationToken = default)
    {
        var clip = await ResolveClipAsync(request.RelativePath, cancellationToken);
        var result = await clipTrimService.TrimAsync(
            new ClipTrimRequest(
                clip,
                request.KeepStartSeconds,
                request.KeepEndSeconds,
                request.RemoveMiddleStartSeconds,
                request.RemoveMiddleEndSeconds),
            cancellationToken);

        changeMonitor.MarkChanged("clip-trimmed");
        return new TrimClipResultDto(
            clip.RelativePath,
            result.OriginalDurationSeconds,
            result.OutputDurationSeconds,
            result.OutputSizeBytes);
    }

    public async Task<ExportOperationDto> ExportNamedClipsAsync(
        bool forceLocalExport = false,
        int? uploaderTagId = null,
        int? subjectTagId = null,
        CancellationToken cancellationToken = default,
        IProgress<ClipExportProgress>? progress = null)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        if (string.IsNullOrWhiteSpace(settings.ExportRootPath))
        {
            throw new InvalidOperationException("Az export mappa még nincs beállítva.");
        }



        var allClips = await clipBrowserService.GetAllClipsAsync(settings.SourceRootPath, cancellationToken);
        var annotations = await LoadAndPruneAnnotationsAsync(settings.SourceRootPath, allClips, cancellationToken);

        var namedClips = allClips
            .Where(clip => annotations.TryGetValue(clip.RelativePath, out var annotation)
                && !string.IsNullOrWhiteSpace(annotation.CustomName))
            .Select(clip => new NamedClip(
                clip,
                annotations[clip.RelativePath].CustomName,
                annotations[clip.RelativePath].UploaderTagId ?? uploaderTagId,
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
            SourceRootPath: settings.SourceRootPath,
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

    public async Task<(string FilePath, string ContentType)> ResolveClipStreamAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var clip = await ResolveClipAsync(relativePath, cancellationToken);
        var contentType = GetContentType(clip.Extension);
        return (clip.FullPath, contentType);
    }

    public async Task<string?> ResolveThumbnailPathAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var clip = await ResolveClipAsync(relativePath, cancellationToken);
        return await thumbnailService.GetThumbnailPathAsync(clip, cancellationToken);
    }

    public async Task SyncMetadataAsync(CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.ServerUrl))
        {
            return;
        }

        var allClips = await clipBrowserService.GetAllClipsAsync(settings.SourceRootPath, cancellationToken);
        var remoteMetadata = await serverHashService.GetUploadedMetadataAsync(settings.ServerUrl, cancellationToken);
        var annotations = await LoadAndPruneAnnotationsAsync(settings.SourceRootPath, allClips, cancellationToken);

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

                await annotationStore.SaveAsync(settings.SourceRootPath, newAnnotation, cancellationToken);
            }
        }

        changeMonitor.MarkChanged("metadata-synced");
    }

    private static readonly HashSet<string> HungarianNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Balázs", "Dávid", "Bence", "Máté", "Gergő", "Tamás", "Péter", "László", "Zoltán", "András", "Gábor", "Attila", "József", "János", "Csaba", "István", "Sándor", "Zsolt", "Bálint", "Márk", "Kristóf", "Norbert", "Levente", "Ádám", "Roland", "Richárd", "Patrik", "Krisztián", "Milán", "Kornél", "Dániel"
    };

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
        var annotations = await LoadAndPruneAnnotationsAsync(settings.SourceRootPath, allClips, cancellationToken);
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
            Page: page,
            PageSize: pageSize,
            Clips: orderedClips
                .Skip((Math.Max(1, page) - 1) * pageSize)
                .Take(pageSize)
                .Select(clip =>
                {
                    annotations.TryGetValue(clip.RelativePath, out var annotation);
                    var assignedName = annotation?.CustomName;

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
                        StreamUrl: $"/api/media/clip?relativePath={Uri.EscapeDataString(clip.RelativePath)}&v={clip.ModifiedAtUtc.UtcTicks}",
                        ThumbnailUrl: $"/api/media/thumbnail?relativePath={Uri.EscapeDataString(clip.RelativePath)}&v={clip.ModifiedAtUtc.UtcTicks}",
                        UploaderTagId: annotation?.UploaderTagId,
                        SubjectTagId: annotation?.SubjectTagId);
                })
                .ToList());
    }

    private async Task<ClipFile> ResolveClipAsync(
        string relativePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidOperationException("A klip relatív útvonala kötelező.");
        }

        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var allClips = await clipBrowserService.GetAllClipsAsync(settings.SourceRootPath, cancellationToken);
        var clip = allClips.FirstOrDefault(item =>
            string.Equals(item.RelativePath, relativePath.Trim(), StringComparison.OrdinalIgnoreCase));

        return clip ?? throw new KeyNotFoundException($"A klip nem található: {relativePath}");
    }

    private async Task<IReadOnlyDictionary<string, ClipAnnotation>> LoadAndPruneAnnotationsAsync(
        string sourceRootPath,
        IReadOnlyList<ClipFile> allClips,
        CancellationToken cancellationToken)
    {
        var loadedAnnotations = await annotationStore.LoadAsync(sourceRootPath, cancellationToken);
        var existingPaths = allClips
            .Select(clip => clip.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var staleKeys = loadedAnnotations.Keys
            .Where(relativePath => !existingPaths.Contains(relativePath))
            .ToList();

        foreach (var staleKey in staleKeys)
        {
            await annotationStore.DeleteAsync(sourceRootPath, staleKey, cancellationToken);
        }

        if (staleKeys.Count == 0)
        {
            return loadedAnnotations;
        }

        return await annotationStore.LoadAsync(sourceRootPath, cancellationToken);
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

    private static string ResolveAbsoluteFolderPath(string sourceRootPath, string? folderRelativePath)
    {
        if (string.IsNullOrWhiteSpace(folderRelativePath))
        {
            return sourceRootPath;
        }

        if (string.Equals(folderRelativePath.Trim(), AllFoldersToken, StringComparison.OrdinalIgnoreCase))
        {
            return sourceRootPath;
        }

        var normalizedRelativePath = folderRelativePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Trim(Path.DirectorySeparatorChar);

        return Path.GetFullPath(Path.Combine(sourceRootPath, normalizedRelativePath));
    }

    private static string NormalizeDirectoryRelativePath(string relativePath)
    {
        return relativePath is "."
            ? string.Empty
            : relativePath.Replace('\\', '/');
    }

    private static string BuildRenamedFileName(string requestedName, string currentFileName)
    {
        var extension = Path.GetExtension(currentFileName);
        var requested = requestedName.Trim();
        var requestedWithoutExtension = requested.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(requested)
            : requested;

        var invalidCharacters = Path.GetInvalidFileNameChars()
            .Concat(['/', '\\'])
            .ToHashSet();

        var sanitizedBaseName = new string(
            requestedWithoutExtension
                .Where(character => !invalidCharacters.Contains(character))
                .ToArray())
            .Trim();

        if (string.IsNullOrWhiteSpace(sanitizedBaseName))
        {
            throw new InvalidOperationException("Az új fájlnév nem lehet üres.");
        }

        return $"{sanitizedBaseName}{extension}";
    }

    private static string? GetParentRelativePath(string currentFolderRelativePath)
    {
        if (string.IsNullOrWhiteSpace(currentFolderRelativePath))
        {
            return null;
        }

        var normalized = currentFolderRelativePath.TrimEnd('/');
        var separatorIndex = normalized.LastIndexOf('/');
        return separatorIndex < 0
            ? string.Empty
            : normalized[..separatorIndex];
    }

    private static void EnsureSourceRootConfigured(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.SourceRootPath))
        {
            throw new InvalidOperationException("Az OBS forrásmappa még nincs beállítva.");
        }

        if (!Directory.Exists(settings.SourceRootPath))
        {
            throw new DirectoryNotFoundException($"Nem található az OBS forrásmappa: {settings.SourceRootPath}");
        }
    }

    private static bool IsSamePath(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
    }

    private static bool RequiresCaseOnlyRename(string currentPath, string targetPath)
    {
        return OperatingSystem.IsWindows()
            && string.Equals(currentPath, targetPath, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(currentPath, targetPath, StringComparison.Ordinal);
    }

    private static string GetContentType(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".mp4" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".mov" => "video/quicktime",
            ".webm" => "video/webm",
            ".flv" => "video/x-flv",
            ".ts" => "video/mp2t",
            ".m4v" => "video/x-m4v",
            _ => "application/octet-stream"
        };
    }
}
