using Klipper.Core.Models;

namespace Klipper.Web.Api.Contracts;

public sealed record SettingsDto(
    string SourceRootPath,
    string ExportRootPath,
    string ServerUrl,
    string ClipSourceMode = "obs",
    string ObsOutputPath = "",
    bool KeepRunningInBackgroundWhenObs = true,
    string MedalClipsJsonPath = "",
    string MedalSourceRootPath = "",
    string ActiveUploaderProfile = "",
    IReadOnlyList<string>? UploaderProfiles = null,
    bool HasApiSecret = false,
    string? ApiSecretPreview = null,
    BuiltInCaptureSettings? BuiltInCapture = null);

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
    int? SuggestedSubjectTagId = null,
    // Nem null, ha a klipet megvágták és az eredetije még megvan: ennyi volt a vágás előtti hossza.
    double? TrimOriginalDurationSeconds = null);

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
    string ServerUrl,
    string? ClipSourceMode = null,
    string? ObsOutputPath = null,
    bool? KeepRunningInBackgroundWhenObs = null,
    string? MedalClipsJsonPath = null,
    string? MedalSourceRootPath = null,
    string? ActiveUploaderProfile = null,
    IReadOnlyList<string>? UploaderProfiles = null,
    string? ApiSecret = null,
    bool? ClearApiSecret = null,
    BuiltInCaptureSettings? BuiltInCapture = null);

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
    long OutputSizeBytes,
    bool CanRevert = false);

public sealed record RevertTrimRequest(string RelativePath);

public sealed record RevertTrimResultDto(
    string RelativePath,
    double RestoredDurationSeconds);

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

public sealed record ObsSorterStatusDto(
    bool IsEnabled,
    bool IsRunning,
    string WatchingPath,
    string OutputRootPath,
    int LoadedGamesCount,
    string? LastSortedClip,
    string? LastSortedFolder,
    DateTimeOffset? LastSortedAtUtc,
    string? LastError,
    string? ActiveWindowSummary);

public sealed record ObsHealthIssueDto(
    string Category,
    string Summary);

public sealed record ObsHealthStatusDto(
    bool IsEnabled,
    bool ObsRunning,
    bool? ReplayBufferActive,
    bool DesktopAudioHealthy,
    bool MicAudioHealthy,
    IReadOnlyList<ObsHealthIssueDto> Issues,
    DateTimeOffset? LastCheckedAtUtc,
    string? LastSilentClipName,
    DateTimeOffset? LastRestartAtUtc,
    string? LastRestartMessage);

public sealed record MicResumeGuardStatusDto(
    bool IsSupported,
    bool IsRunning,
    int TrackedUsbMicCount,
    string? LastMessage,
    DateTimeOffset? LastCheckAtUtc,
    DateTimeOffset? LastRecoveryAtUtc);

public sealed record ObsRestartResultDto(
    bool Ok,
    string Message,
    ObsHealthStatusDto Health);

public sealed record SystemInfoDto(
    string Platform,
    string OsDescription,
    string Version,
    string InstallMode,
    bool KeepRunningInBackground,
    ObsSorterStatusDto ObsSorter,
    bool AutostartEnabled = false,
    string? AutostartPath = null,
    string? AutostartError = null,
    bool FfmpegAvailable = false,
    ObsHealthStatusDto? ObsHealth = null,
    MicResumeGuardStatusDto? MicResumeGuard = null);

public sealed record FfmpegStatusDto(
    bool IsAvailable,
    string? FfmpegPath,
    string? FfprobePath,
    string ManagedDirectory);

public sealed record UpdateCheckDto(
    string InstallMode,
    string CurrentVersion,
    string LatestVersion,
    bool UpdateAvailable,
    bool CanApply,
    string Summary,
    string? ReleaseUrl,
    string? AssetName,
    string? Warning);

public sealed record UpdateApplyDto(
    bool Started,
    bool Restarting,
    string Message);

public sealed record PickFolderRequest(string? InitialPath = null);
public sealed record PickFolderResponseDto(string? Path);

public sealed record UploaderProfileItemDto(
    string Name,
    int? ServerTagId,
    bool IsOnServer,
    bool IsCustom,
    bool IsActive);

public sealed record UploaderProfilesStateDto(
    string ActiveProfile,
    IReadOnlyList<UploaderProfileItemDto> Profiles,
    bool ServerReachable,
    string? Warning = null);

public sealed record CreateUploaderProfileRequest(string Name, bool SetActive = true);
public sealed record SelectUploaderProfileRequest(string Name);
