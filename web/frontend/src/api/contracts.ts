export type ClipSourceMode = 'obs' | 'medal'

export interface SettingsDto {
  sourceRootPath: string
  exportRootPath: string
  serverUrl: string
  clipSourceMode: ClipSourceMode
  obsOutputPath: string
  keepRunningInBackgroundWhenObs: boolean
  medalClipsJsonPath: string
  medalSourceRootPath: string
  activeUploaderProfile: string
  uploaderProfiles: string[]
  hasApiSecret?: boolean
  apiSecretPreview?: string | null
  apiSecret?: string
  clearApiSecret?: boolean
}

export interface FolderItemDto {
  name: string
  relativePath: string
}

export interface TagDto {
  id: number
  name: string
  usage_count: number
}

export interface ClipItemDto {
  relativePath: string
  fileName: string
  defaultDisplayName: string
  displayName: string
  assignedName: string | null
  directoryRelativePath: string
  sizeBytes: number
  modifiedAtUtc: string
  streamUrl: string
  thumbnailUrl: string
  uploaderTagId: number | null
  subjectTagId: number | null
  suggestedSubjectTagId: number | null
}

export interface WorkspaceStateDto {
  settings: SettingsDto
  sourceRootAvailable: boolean
  currentFolderRelativePath: string
  currentFolderLabel: string
  parentFolderRelativePath: string | null
  canNavigateUp: boolean
  readyClipCount: number
  readyClipLabel: string
  canExportNamedClips: boolean
  statusMessage: string
  folders: FolderItemDto[]
  clips: ClipItemDto[]
  totalClipsInFolder: number
  page: number
  pageSize: number
}

export interface UpdateSettingsRequest {
  sourceRootPath: string
  exportRootPath: string
  serverUrl: string
  clipSourceMode?: ClipSourceMode
  obsOutputPath?: string
  keepRunningInBackgroundWhenObs?: boolean
  medalClipsJsonPath?: string
  medalSourceRootPath?: string
  activeUploaderProfile?: string
  uploaderProfiles?: string[]
  apiSecret?: string
  clearApiSecret?: boolean
}

export interface UploaderProfileItemDto {
  name: string
  serverTagId: number | null
  isOnServer: boolean
  isCustom: boolean
  isActive: boolean
}

export interface UploaderProfilesStateDto {
  activeProfile: string
  profiles: UploaderProfileItemDto[]
  serverReachable: boolean
  warning: string | null
}

export interface ObsSorterStatusDto {
  isEnabled: boolean
  isRunning: boolean
  watchingPath: string
  outputRootPath: string
  loadedGamesCount: number
  lastSortedClip: string | null
  lastSortedFolder: string | null
  lastSortedAtUtc: string | null
  lastError: string | null
  activeWindowSummary: string | null
}

export interface ObsHealthIssueDto {
  category: string
  summary: string
}

export interface ObsHealthStatusDto {
  isEnabled: boolean
  obsRunning: boolean
  replayBufferActive: boolean | null
  desktopAudioHealthy: boolean
  micAudioHealthy: boolean
  issues: ObsHealthIssueDto[]
  lastCheckedAtUtc: string | null
  lastSilentClipName: string | null
  lastRestartAtUtc: string | null
  lastRestartMessage: string | null
}

export interface MicResumeGuardStatusDto {
  isSupported: boolean
  isRunning: boolean
  trackedUsbMicCount: number
  lastMessage: string | null
  lastCheckAtUtc: string | null
  lastRecoveryAtUtc: string | null
}

export interface ObsRestartResultDto {
  ok: boolean
  message: string
  health: ObsHealthStatusDto
}

export interface SystemInfoDto {
  platform: 'windows' | 'linux' | 'macos' | 'other'
  osDescription: string
  version: string
  installMode: 'git' | 'release'
  keepRunningInBackground: boolean
  obsSorter: ObsSorterStatusDto
  autostartEnabled: boolean
  autostartPath: string | null
  autostartError: string | null
  ffmpegAvailable?: boolean
  obsHealth?: ObsHealthStatusDto | null
  micResumeGuard?: MicResumeGuardStatusDto | null
}

export interface FfmpegStatusDto {
  isAvailable: boolean
  ffmpegPath: string | null
  ffprobePath: string | null
  managedDirectory: string
}

export interface UpdateCheckDto {
  installMode: 'git' | 'release'
  currentVersion: string
  latestVersion: string
  updateAvailable: boolean
  canApply: boolean
  summary: string
  releaseUrl: string | null
  assetName: string | null
  warning: string | null
}

export interface UpdateApplyDto {
  started: boolean
  restarting: boolean
  message: string
}

export interface SaveAnnotationRequest {
  relativePath: string
  customName: string
  uploaderTagId?: number | null
  subjectTagId?: number | null
  learnSubject?: boolean
}

export interface RenameClipRequest {
  relativePath: string
  newFileName: string
}

export interface RenameClipResultDto {
  oldRelativePath: string
  newRelativePath: string
  newFileName: string
}

export interface TrimClipRequest {
  relativePath: string
  keepStartSeconds: number
  keepEndSeconds: number
  removeMiddleStartSeconds?: number | null
  removeMiddleEndSeconds?: number | null
}

export interface TrimClipResultDto {
  relativePath: string
  originalDurationSeconds: number
  outputDurationSeconds: number
  outputSizeBytes: number
}

export interface MergeClipsRequest { relativePaths: string[]; customName?: string }
export interface MergePreviewPartDto {
  relativePath: string
  fileName: string
  durationSeconds: number
  timelineStartSeconds: number
  skipSeconds: number
  keepSeconds: number
  gapBeforeSeconds: number
}
export interface MergePreviewDto {
  parts: MergePreviewPartDto[]
  outputDurationSeconds: number
  removedOverlapSeconds: number
  removedGapSeconds: number
  recordedAtUtc: string
}
export interface MergeResultDto {
  relativePath: string
  outputDurationSeconds: number
  undoId: string
  warnings: string[]
}
export interface MergeUndoDto { id: string; name: string; sourceCount: number }

export interface ExportRequest {
  forceLocalExport: boolean
  uploaderTagId?: number | null
  subjectTagId?: number | null
}

export interface ExportOperationDto {
  requestedCount: number
  exportedCount: number
  uploadedCount: number
  alreadyUploadedCount: number
  failedCount: number
  finalExportRootPath: string
  messages: string[]
}

export interface ExportProgressDto {
  isRunning: boolean
  phase: 'idle' | 'waiting' | 'preparing' | 'hashing' | 'rendering' | 'uploading' | 'publishing' | 'cancelling' | 'cancelled' | 'completed' | 'failed'
  message: string
  percent: number
  completed: number
  total: number
  startedAtUtc: string | null
  updatedAtUtc: string
}
