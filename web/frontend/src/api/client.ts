import type {
  CaptureActionResultDto,
  CaptureDeviceListDto,
  CaptureStatusDto,
  ExportOperationDto,
  ExportProgressDto,
  ExportRequest,
  FfmpegStatusDto,
  MicResumeGuardStatusDto,
  ObsHealthStatusDto,
  ObsRestartResultDto,
  RenameClipRequest,
  RenameClipResultDto,
  RevertTrimResultDto,
  SaveAnnotationRequest,
  SystemInfoDto,
  TagDto,
  TrimClipRequest,
  TrimClipResultDto,
  UpdateApplyDto,
  UpdateCheckDto,
  UpdateSettingsRequest,
  UploaderProfilesStateDto,
  WorkspaceStateDto,
  MergeClipsRequest,
  MergePreviewDto,
  MergeResultDto,
  MergeUndoDto,
} from './contracts'

async function readProblem(response: Response): Promise<never> {
  let message = `HTTP ${response.status}`

  try {
    const payload = (await response.json()) as { detail?: string; title?: string }
    message = payload.detail ?? payload.title ?? message
  } catch {
    message = await response.text()
  }

  throw new Error(message || 'Ismeretlen szerverhiba.')
}

async function requestJson<T>(input: RequestInfo, init?: RequestInit): Promise<T> {
  const response = await fetch(input, init)
  if (!response.ok) {
    return readProblem(response)
  }

  return (await response.json()) as T
}

async function requestVoid(input: RequestInfo, init?: RequestInit): Promise<void> {
  const response = await fetch(input, init)
  if (!response.ok) {
    return readProblem(response)
  }
}

export interface VatiVisionShareResponse {
  ok: boolean
  sourceKey?: string
  windowTitle?: string
  message: string
}

export function shareWithVatiVision(): Promise<VatiVisionShareResponse> {
  return requestJson<VatiVisionShareResponse>('/api/system/vativision/share', {
    method: 'POST',
  })
}

export function fetchSystemInfo(): Promise<SystemInfoDto> {
  return requestJson<SystemInfoDto>('/api/system/info')
}

export function fetchFfmpegStatus(): Promise<FfmpegStatusDto> {
  return requestJson<FfmpegStatusDto>('/api/system/ffmpeg/status')
}

export function installFfmpeg(): Promise<FfmpegStatusDto> {
  return requestJson<FfmpegStatusDto>('/api/system/ffmpeg/install', {
    method: 'POST',
  })
}

export function checkForUpdate(): Promise<UpdateCheckDto> {
  return requestJson<UpdateCheckDto>('/api/system/update/check')
}

export function applyUpdate(): Promise<UpdateApplyDto> {
  return requestJson<UpdateApplyDto>('/api/system/update/apply', {
    method: 'POST',
  })
}

export function pickFolder(initialPath?: string): Promise<{ path: string | null }> {
  return requestJson<{ path: string | null }>('/api/system/pick-folder', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ initialPath: initialPath ?? null }),
  })
}

export function shutdownApp(): Promise<{ ok: boolean }> {
  return requestJson<{ ok: boolean }>('/api/system/shutdown', {
    method: 'POST',
  })
}

export function checkObsHealth(): Promise<ObsHealthStatusDto> {
  return requestJson<ObsHealthStatusDto>('/api/system/obs/check', {
    method: 'POST',
  })
}

export function restartObs(): Promise<ObsRestartResultDto> {
  return requestJson<ObsRestartResultDto>('/api/system/obs/restart', {
    method: 'POST',
  })
}

export function recoverMic(): Promise<MicResumeGuardStatusDto> {
  return requestJson<MicResumeGuardStatusDto>('/api/system/mic/recover', {
    method: 'POST',
  })
}

// ---- Beépített rögzítő -------------------------------------------------------

export function fetchCaptureStatus(): Promise<CaptureStatusDto> {
  return requestJson<CaptureStatusDto>('/api/capture/status')
}

export function fetchCaptureDevices(): Promise<CaptureDeviceListDto> {
  return requestJson<CaptureDeviceListDto>('/api/capture/devices')
}

function postCaptureAction(path: string): Promise<CaptureActionResultDto> {
  return requestJson<CaptureActionResultDto>(`/api/capture/${path}`, { method: 'POST' })
}

export function startCapture(): Promise<CaptureActionResultDto> {
  return postCaptureAction('start')
}

export function stopCapture(): Promise<CaptureActionResultDto> {
  return postCaptureAction('stop')
}

export function restartCapture(): Promise<CaptureActionResultDto> {
  return postCaptureAction('restart')
}

export function saveCaptureReplay(kind: 'short' | 'long'): Promise<CaptureActionResultDto> {
  return postCaptureAction(`save?kind=${kind}`)
}

export function startCaptureRecording(): Promise<CaptureActionResultDto> {
  return postCaptureAction('recording/start')
}

export function stopCaptureRecording(): Promise<CaptureActionResultDto> {
  return postCaptureAction('recording/stop')
}

export function grantCapturePermission(): Promise<CaptureActionResultDto> {
  return postCaptureAction('grant-permission')
}

export function fetchUploaderProfiles(): Promise<UploaderProfilesStateDto> {
  return requestJson<UploaderProfilesStateDto>('/api/workspace/profiles')
}

export function createUploaderProfile(name: string, setActive = true): Promise<UploaderProfilesStateDto> {
  return requestJson<UploaderProfilesStateDto>('/api/workspace/profiles', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name, setActive }),
  })
}

export function selectActiveUploaderProfile(name: string): Promise<UploaderProfilesStateDto> {
  return requestJson<UploaderProfilesStateDto>('/api/workspace/profiles/active', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name }),
  })
}

export function deleteUploaderProfile(name: string): Promise<UploaderProfilesStateDto> {
  return requestJson<UploaderProfilesStateDto>(`/api/workspace/profiles?name=${encodeURIComponent(name)}`, {
    method: 'DELETE',
  })
}

export async function fetchSystemHealth(): Promise<{ ok: boolean; instanceId: string | null }> {
  try {
    const response = await fetch('/api/system/health', { cache: 'no-store' })
    if (!response.ok) return { ok: false, instanceId: null }
    const payload = (await response.json()) as { status?: string; instanceId?: string }
    return {
      ok: payload.status === 'ok',
      instanceId: payload.instanceId ?? null,
    }
  } catch {
    return { ok: false, instanceId: null }
  }
}

export async function checkSystemHealth(): Promise<boolean> {
  const health = await fetchSystemHealth()
  return health.ok
}

export function fetchWorkspace(folder: string | null, page: number, pageSize: number): Promise<WorkspaceStateDto> {
  const params = new URLSearchParams()
  if (folder) params.append('folder', folder)
  params.append('page', page.toString())
  params.append('pageSize', pageSize.toString())
  return requestJson<WorkspaceStateDto>(`/api/workspace?${params.toString()}`)
}

export function updateSettings(request: UpdateSettingsRequest): Promise<WorkspaceStateDto> {
  return requestJson<WorkspaceStateDto>('/api/workspace/settings', {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(request),
  })
}

export function saveAnnotation(request: SaveAnnotationRequest): Promise<void> {
  return requestVoid('/api/workspace/annotations', {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(request),
  })
}

export function clearAnnotation(relativePath: string): Promise<void> {
  return requestVoid(`/api/workspace/annotations?relativePath=${encodeURIComponent(relativePath)}`, {
    method: 'DELETE',
  })
}

export function renameClip(request: RenameClipRequest): Promise<RenameClipResultDto> {
  return requestJson<RenameClipResultDto>('/api/workspace/clips/rename', {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(request),
  })
}

export function deleteClip(relativePath: string): Promise<void> {
  return requestVoid(`/api/workspace/clips?relativePath=${encodeURIComponent(relativePath)}`, {
    method: 'DELETE',
  })
}

export function trimClip(request: TrimClipRequest): Promise<TrimClipResultDto> {
  return requestJson<TrimClipResultDto>('/api/workspace/clips/trim', {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(request),
  })
}

export function revertTrim(relativePath: string): Promise<RevertTrimResultDto> {
  return requestJson<RevertTrimResultDto>('/api/workspace/clips/trim/undo', {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
    },
    body: JSON.stringify({ relativePath }),
  })
}

export function exportNamedClips(request: ExportRequest): Promise<ExportOperationDto | null> {
  return requestJson<ExportOperationDto | null>('/api/workspace/export', {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(request),
  })
}

export function fetchExportProgress(): Promise<ExportProgressDto> {
  return requestJson<ExportProgressDto>('/api/workspace/export/progress')
}

export function cancelExport(): Promise<ExportProgressDto> {
  return requestJson<ExportProgressDto>('/api/workspace/export/cancel', { method: 'POST' })
}

export async function fetchTags(serverUrl: string): Promise<TagDto[]> {
  const tags = await requestJson<TagDto[]>(`${serverUrl.replace(/\/$/, '')}/api/tags`)
  return tags.toSorted((left, right) => right.usage_count - left.usage_count)
}

export function syncMetadata(): Promise<void> {
  return requestVoid('/api/workspace/sync-metadata', {
    method: 'POST',
  })
}

export function previewMerge(request: MergeClipsRequest, signal?: AbortSignal): Promise<MergePreviewDto> {
  return requestJson('/api/workspace/clips/merge/preview', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(request), signal,
  })
}
export function mergeClips(request: MergeClipsRequest): Promise<MergeResultDto> {
  return requestJson('/api/workspace/clips/merge', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(request),
  })
}
export function fetchMergeUndo(): Promise<MergeUndoDto | null> {
  return requestJson('/api/workspace/clips/merge/undo')
}
export function undoMerge(id: string): Promise<{ restoredRelativePaths: string[] }> {
  return requestJson('/api/workspace/clips/merge/undo', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ id }),
  })
}
