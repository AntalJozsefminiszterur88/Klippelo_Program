export type ClipSourceMode = 'obs' | 'medal' | 'builtin'

/** A beépített rögzítő (klipper-capture) beállításai. */
export interface BuiltInCaptureSettings {
  autoStart: boolean
  monitor: string
  fps: number
  codec: 'h264' | 'hevc' | 'av1'
  bitrateKbps: number
  maxHeight: number
  drawCursor: boolean
  videoBackend: 'auto' | 'kms' | 'x11'
  shortClipSeconds: number
  longClipSeconds: number
  shortClipHotkey: string
  longClipHotkey: string
  captureSystemAudio: boolean
  systemAudioDevice: string
  systemVolumePercent: number
  captureMicrophone: boolean
  microphoneDevice: string
  microphoneVolumePercent: number
  audioOffsetMs: number
  saveSound: boolean
  saveSoundDevice: string
  saveSoundVolumePercent: number
}

export const defaultBuiltInCaptureSettings: BuiltInCaptureSettings = {
  autoStart: true,
  monitor: '',
  fps: 60,
  codec: 'h264',
  bitrateKbps: 12000,
  maxHeight: 0,
  drawCursor: true,
  videoBackend: 'auto',
  shortClipSeconds: 15,
  longClipSeconds: 30,
  shortClipHotkey: 'PageDown',
  longClipHotkey: 'PageUp',
  captureSystemAudio: true,
  systemAudioDevice: '',
  systemVolumePercent: 100,
  captureMicrophone: true,
  microphoneDevice: '',
  microphoneVolumePercent: 100,
  audioOffsetMs: 0,
  saveSound: true,
  saveSoundDevice: '',
  saveSoundVolumePercent: 50,
}

export interface CaptureAudioSourceStatus {
  enabled: boolean
  connected: boolean
  levelDb: number
  silentSeconds: number
}

export type CaptureState = 'disabled' | 'missing' | 'stopped' | 'starting' | 'capturing' | 'error'

/** A beépített rögzítő élő állapota (/api/capture/status és az eseményfolyam). */
export interface CaptureStatusDto {
  modeEnabled: boolean
  engineAvailable: boolean
  enginePath: string | null
  engineVersion: string | null
  state: CaptureState
  error: string | null
  stoppedByUser: boolean
  fps: number
  targetFps: number
  framesDropped: number
  encoder: string
  videoBackend: string
  width: number
  height: number
  bufferSeconds: number
  bufferBytes: number
  bufferTargetSeconds: number
  systemAudio: CaptureAudioSourceStatus
  microphone: CaptureAudioSourceStatus
  recording: boolean
  recordingPath: string | null
  recordingSeconds: number
  lastSavedClip: string | null
  lastSavedAtUtc: string | null
  lastSavedSeconds: number | null
  lastSaveError: string | null
  hotkeyWarning: string | null
  needsScreenPermission: boolean
  restartCount: number
  shortClipSeconds: number
  longClipSeconds: number
  updatedAtUtc: string
}

export interface CaptureMonitorInfo {
  id: string
  name: string
  width: number
  height: number
  refresh: number
  primary: boolean
}

export interface CaptureAudioDeviceInfo {
  id: string
  name: string
  isDefault: boolean
}

export interface CaptureDeviceListDto {
  monitors: CaptureMonitorInfo[]
  audioOutputs: CaptureAudioDeviceInfo[]
  audioInputs: CaptureAudioDeviceInfo[]
}

export interface CaptureActionResultDto {
  ok: boolean
  message: string
  status: CaptureStatusDto
}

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
  builtInCapture?: BuiltInCaptureSettings | null
}

export interface FolderItemDto {
  name: string
  relativePath: string
}

export interface TagDto {
  id: number
  name: string
  usage_count: number
  is_uploader?: boolean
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
  /** Nem null, ha a klipet megvágták és az eredetije még megvan: a vágás előtti hossz. */
  trimOriginalDurationSeconds?: number | null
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
  builtInCapture?: BuiltInCaptureSettings | null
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
  canRevert?: boolean
}

export interface RevertTrimResultDto {
  relativePath: string
  restoredDurationSeconds: number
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
