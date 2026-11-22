import type {
  ExportOperationDto,
  ExportProgressDto,
  ExportRequest,
  RenameClipRequest,
  RenameClipResultDto,
  SaveAnnotationRequest,
  TagDto,
  TrimClipRequest,
  TrimClipResultDto,
  UpdateSettingsRequest,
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
