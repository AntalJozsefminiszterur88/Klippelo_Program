export interface SettingsDto {
  sourceRootPath: string
  exportRootPath: string
  serverUrl: string
}

export interface FolderItemDto {
  name: string
  relativePath: string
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
}

export interface UpdateSettingsRequest {
  sourceRootPath: string
  exportRootPath: string
  serverUrl: string
}

export interface SaveAnnotationRequest {
  relativePath: string
  customName: string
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

export interface ExportRequest {
  forceLocalExport: boolean
}

export interface ExportOperationDto {
  requestedCount: number
  exportedCount: number
  alreadyUploadedCount: number
  failedCount: number
  finalExportRootPath: string
  messages: string[]
}
