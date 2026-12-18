namespace Klipper.Web.Api.Contracts;

public sealed record SettingsDto(
    string SourceRootPath,
    string ExportRootPath,
    string ServerUrl);

public sealed record FolderItemDto(
    string Name,
    string RelativePath);

public sealed record ClipItemDto(
    string RelativePath,
    string FileName,
    string DefaultDisplayName,
    string DisplayName,
    string? AssignedName,
    string DirectoryRelativePath,
    long SizeBytes,
    DateTimeOffset ModifiedAtUtc,
    string StreamUrl,
    string ThumbnailUrl,
    int? UploaderTagId,
    int? SubjectTagId,
    int? SuggestedSubjectTagId = null);

public sealed record WorkspaceStateDto(
    SettingsDto Settings,
    bool SourceRootAvailable,
    string CurrentFolderRelativePath,
    string CurrentFolderLabel,
    string? ParentFolderRelativePath,
    bool CanNavigateUp,
    int ReadyClipCount,
    string ReadyClipLabel,
    bool CanExportNamedClips,
    string StatusMessage,
    IReadOnlyList<FolderItemDto> Folders,
    IReadOnlyList<ClipItemDto> Clips,
    int TotalClipsInFolder,
    int Page,
    int PageSize);

public sealed record UpdateSettingsRequest(
    string SourceRootPath,
    string ExportRootPath,
    string ServerUrl);

public sealed record SaveAnnotationRequest(
    string RelativePath,
    string CustomName,
    int? UploaderTagId = null,
    int? SubjectTagId = null,
    bool LearnSubject = false);

public sealed record RenameClipRequest(
    string RelativePath,
    string NewFileName);

public sealed record RenameClipResultDto(
    string OldRelativePath,
    string NewRelativePath,
    string NewFileName);

public sealed record TrimClipRequest(
    string RelativePath,
    double KeepStartSeconds,
    double KeepEndSeconds,
    double? RemoveMiddleStartSeconds = null,
    double? RemoveMiddleEndSeconds = null);

public sealed record TrimClipResultDto(
    string RelativePath,
    double OriginalDurationSeconds,
    double OutputDurationSeconds,
    long OutputSizeBytes);

public sealed record ExportRequestDto(
    bool ForceLocalExport,
    int? UploaderTagId = null,
    int? SubjectTagId = null);

public sealed record ExportOperationDto(
    int RequestedCount,
    int ExportedCount,
    int AlreadyUploadedCount,
    int FailedCount,
    string FinalExportRootPath,
    IReadOnlyList<string> Messages,
    int UploadedCount = 0);

public sealed record ExportProgressDto(
    bool IsRunning,
    string Phase,
    string Message,
    int Percent,
    int Completed,
    int Total,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record SourceRootEventDto(
    long Revision,
    string Reason,
    DateTimeOffset ChangedAtUtc);

public sealed record MergeClipsRequest(IReadOnlyList<string> RelativePaths, string? CustomName = null);
public sealed record MergePreviewPartDto(string RelativePath, string FileName, double DurationSeconds,
    double TimelineStartSeconds, double SkipSeconds, double KeepSeconds, double GapBeforeSeconds);
public sealed record MergePreviewDto(IReadOnlyList<MergePreviewPartDto> Parts, double OutputDurationSeconds,
    double RemovedOverlapSeconds, double RemovedGapSeconds, DateTimeOffset RecordedAtUtc);
public sealed record MergeResultDto(string RelativePath, double OutputDurationSeconds, string UndoId, IReadOnlyList<string> Warnings);
public sealed record MergeUndoDto(string Id, string Name, int SourceCount);
public sealed record UndoMergeRequest(string Id);
public sealed record MergeUndoResultDto(IReadOnlyList<string> RestoredRelativePaths);
