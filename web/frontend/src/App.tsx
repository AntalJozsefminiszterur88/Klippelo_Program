import {
  startTransition,
  useEffect,
  useMemo,
  useRef,
  useState,
  type MouseEvent,
} from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  clearAnnotation,
  deleteClip,
  exportNamedClips,
  fetchExportProgress,
  fetchWorkspace,
  saveAnnotation,
  syncMetadata,
  trimClip,
  updateSettings,
} from './api/client'
import type { ClipItemDto, ExportOperationDto, SettingsDto } from './api/contracts'
import { useSourceRootEvents } from './hooks/useSourceRootEvents'
import { formatBytes, formatDateTime } from './lib/formatters'

type ScreenMode = 'workspace' | 'settings'
type ClipContextMenuState = {
  clip: ClipItemDto
  x: number
  y: number
}

const HungarianNames = ['Balázs', 'Dávid', 'Bence', 'Máté', 'Gergő', 'Tamás', 'Péter', 'László', 'Zoltán', 'András', 'Gábor', 'Attila', 'József', 'János', 'Csaba', 'István', 'Sándor', 'Zsolt', 'Bálint', 'Márk', 'Kristóf', 'Norbert', 'Levente', 'Ádám', 'Roland', 'Richárd', 'Patrik', 'Krisztián', 'Milán', 'Kornél', 'Dániel']
const defaultUploaderName = 'Balázs'

const allFoldersToken = '__all__'

function formatSeconds(value: number): string {
  if (!Number.isFinite(value)) return '0:00.0'
  const safeValue = Math.max(0, value)
  const minutes = Math.floor(safeValue / 60)
  const seconds = safeValue - minutes * 60
  return `${minutes}:${seconds.toFixed(1).padStart(4, '0')}`
}

function clamp(value: number, minimum: number, maximum: number): number {
  return Math.min(maximum, Math.max(minimum, value))
}

function isEditableTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) {
    return false
  }

  return (
    target.isContentEditable ||
    target.tagName === 'INPUT' ||
    target.tagName === 'TEXTAREA' ||
    target.tagName === 'SELECT'
  )
}

function App() {
  const queryClient = useQueryClient()
  const [screenMode, setScreenMode] = useState<ScreenMode>('workspace')
  const [currentFolder, setCurrentFolder] = useState<string | null>(allFoldersToken)
  const [currentPage, setCurrentPage] = useState(1)
  const CLIPS_PER_PAGE = 42
  const [selectedClipPath, setSelectedClipPath] = useState<string | null>(null)
  const [contextMenu, setContextMenu] = useState<ClipContextMenuState | null>(null)
  const [pendingName, setPendingName] = useState('')
  const [draftSettings, setDraftSettings] = useState<SettingsDto>({
    sourceRootPath: '',
    exportRootPath: '',
    serverUrl: '',
  })
  const [exportResult, setExportResult] = useState<ExportOperationDto | null>(null)
  const [trimMode, setTrimMode] = useState(false)
  const [trimDuration, setTrimDuration] = useState(0)
  const [trimStart, setTrimStart] = useState(0)
  const [trimEnd, setTrimEnd] = useState(0)
  const [middleCutEnabled, setMiddleCutEnabled] = useState(false)
  const [middleCutStart, setMiddleCutStart] = useState(0)
  const [middleCutEnd, setMiddleCutEnd] = useState(0)
  const [trimPreviewing, setTrimPreviewing] = useState(false)
  const [playbackSeconds, setPlaybackSeconds] = useState(0)
  const pendingScrollRestoreRef = useRef<number | null>(null)
  const videoElementRef = useRef<HTMLVideoElement | null>(null)
  const contextMenuRef = useRef<HTMLDivElement | null>(null)
  const pendingAutoplayRef = useRef(false)
  const pendingDeletedSelectionRef = useRef<string | null | undefined>(undefined)

  const workspaceQuery = useQuery({
    queryKey: ['workspace', currentFolder ?? 'root', currentPage],
    queryFn: () => fetchWorkspace(currentFolder, currentPage, CLIPS_PER_PAGE),
  })

  const workspace = workspaceQuery.data

  const exportProgressQuery = useQuery({
    queryKey: ['export-progress'],
    queryFn: fetchExportProgress,
    refetchInterval: 500,
  })
  const exportProgress = exportProgressQuery.data



  useEffect(() => {
    setCurrentPage(1)
  }, [currentFolder])

  useSourceRootEvents(() => {
    queryClient.invalidateQueries({ queryKey: ['workspace'] })
  })

  useEffect(() => {
    if (!workspace) {
      return
    }

    setDraftSettings(workspace.settings)
  }, [workspace])

  useEffect(() => {
    if (!workspace) {
      return
    }

    const stillExists = workspace.clips.some((clip) => clip.relativePath === selectedClipPath)
    if (stillExists) {
      pendingDeletedSelectionRef.current = undefined
      return
    }

    const preferredClipPath = pendingDeletedSelectionRef.current
    pendingDeletedSelectionRef.current = undefined

    const nextClip =
      (preferredClipPath
        ? workspace.clips.find((clip) => clip.relativePath === preferredClipPath)
        : null) ?? workspace.clips[0]

    if ((nextClip?.relativePath ?? null) !== selectedClipPath) {
      setSelectedClipPath(nextClip?.relativePath ?? null)
    }
  }, [workspace, selectedClipPath])

  const selectedClip = useMemo(
    () => workspace?.clips.find((clip) => clip.relativePath === selectedClipPath) ?? null,
    [selectedClipPath, workspace],
  )
  const currentClipIndex = useMemo(
    () => workspace?.clips.findIndex((clip) => clip.relativePath === selectedClipPath) ?? -1,
    [selectedClipPath, workspace],
  )
  const hasPreviousClip = currentClipIndex > 0
  const hasNextClip = workspace ? currentClipIndex >= 0 && currentClipIndex < workspace.clips.length - 1 : false

  const { data: tags = [] } = useQuery({
    queryKey: ['tags', workspace?.settings.serverUrl],
    queryFn: async () => {
      const serverUrl = workspace?.settings.serverUrl
      if (!serverUrl) return []
      const res = await fetch(`${serverUrl}/api/tags`)
      if (!res.ok) return []
      const data = await res.json()
      return data.sort((a: any, b: any) => b.usage_count - a.usage_count)
    },
    enabled: !!workspace?.settings.serverUrl,
  })

  const [uploaderTagId, setUploaderTagId] = useState<number | ''>('')
  const [subjectTagId, setSubjectTagId] = useState<number | ''>('')

  useEffect(() => {
    if (!selectedClip || tags.length === 0) {
      setUploaderTagId('')
      setSubjectTagId('')
      return
    }

    if (selectedClip.uploaderTagId) {
      setUploaderTagId(selectedClip.uploaderTagId)
    } else {
      const defaultUploaderTag = tags.find((t: any) => t.name === defaultUploaderName)
      setUploaderTagId(defaultUploaderTag?.id ?? '')
    }

    if (selectedClip.subjectTagId) {
      setSubjectTagId(selectedClip.subjectTagId)
    } else {
      const folderName = selectedClip.directoryRelativePath
      if (folderName) {
        const folderLower = folderName.toLowerCase()
        const matchedTag = tags.find((t: any) => folderLower.includes(t.name.toLowerCase()))
        if (matchedTag) {
          setSubjectTagId(matchedTag.id)
          return
        }
      }
      setSubjectTagId('')
    }
  }, [selectedClip?.relativePath, tags])

  useEffect(() => {
    setPendingName(selectedClip?.assignedName ?? '')
  }, [selectedClip?.relativePath, selectedClip?.assignedName])

  useEffect(() => {
    setTrimMode(false)
    setTrimDuration(0)
    setTrimStart(0)
    setTrimEnd(0)
    setMiddleCutEnabled(false)
    setMiddleCutStart(0)
    setMiddleCutEnd(0)
    setTrimPreviewing(false)
    setPlaybackSeconds(0)
  }, [selectedClip?.relativePath])

  useEffect(() => {
    if (!pendingAutoplayRef.current || !selectedClip) {
      return
    }

    pendingAutoplayRef.current = false

    const frameId = requestAnimationFrame(() => {
      void videoElementRef.current?.play().catch(() => {
        // The browser may still reject autoplay in some environments.
      })
    })

    return () => {
      cancelAnimationFrame(frameId)
    }
  }, [selectedClip?.relativePath, selectedClip])

  useEffect(() => {
    if (pendingScrollRestoreRef.current === null || !workspaceQuery.isSuccess) {
      return
    }

    const scrollTop = pendingScrollRestoreRef.current
    pendingScrollRestoreRef.current = null

    requestAnimationFrame(() => {
      window.scrollTo({
        top: scrollTop,
        left: 0,
        behavior: 'auto',
      })
    })
  }, [workspaceQuery.dataUpdatedAt, workspaceQuery.isSuccess])

  useEffect(() => {
    if (!contextMenu) {
      return
    }

    const stillExists = workspace?.clips.some((clip) => clip.relativePath === contextMenu.clip.relativePath)
    if (stillExists === false) {
      setContextMenu(null)
    }
  }, [contextMenu, workspace])

  useEffect(() => {
    if (!contextMenu) {
      return
    }

    function handlePointerDown(event: PointerEvent) {
      if (contextMenuRef.current?.contains(event.target as Node)) {
        return
      }

      setContextMenu(null)
    }

    function handleKeyDown(event: KeyboardEvent) {
      if (event.key === 'Escape') {
        setContextMenu(null)
      }
    }

    function handleViewportChange() {
      setContextMenu(null)
    }

    window.addEventListener('pointerdown', handlePointerDown)
    window.addEventListener('keydown', handleKeyDown)
    window.addEventListener('resize', handleViewportChange)
    window.addEventListener('scroll', handleViewportChange, true)

    return () => {
      window.removeEventListener('pointerdown', handlePointerDown)
      window.removeEventListener('keydown', handleKeyDown)
      window.removeEventListener('resize', handleViewportChange)
      window.removeEventListener('scroll', handleViewportChange, true)
    }
  }, [contextMenu])

  useEffect(() => {
    if (screenMode !== 'workspace' || trimMode) {
      return
    }

    function handleKeyDown(event: KeyboardEvent) {
      if (
        event.defaultPrevented ||
        event.repeat ||
        event.altKey ||
        event.ctrlKey ||
        event.metaKey ||
        isEditableTarget(event.target)
      ) {
        return
      }

      if (event.key === 'ArrowLeft') {
        event.preventDefault()
        handleSelectAdjacentClip(-1)
        return
      }

      if (event.key === 'ArrowRight') {
        event.preventDefault()
        handleSelectAdjacentClip(1)
      }
    }

    window.addEventListener('keydown', handleKeyDown)
    return () => {
      window.removeEventListener('keydown', handleKeyDown)
    }
  }, [screenMode, trimMode, workspace, currentClipIndex])

  const saveSettingsMutation = useMutation({
    mutationFn: updateSettings,
    onSuccess: async () => {
      setCurrentFolder(allFoldersToken)
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
      setScreenMode('workspace')
    },
  })

  const saveAnnotationMutation = useMutation({
    mutationFn: saveAnnotation,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
    },
  })

  const clearAnnotationMutation = useMutation({
    mutationFn: clearAnnotation,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
    },
  })

  const deleteClipMutation = useMutation({
    mutationFn: deleteClip,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
    },
  })

  const syncMetadataMutation = useMutation({
    mutationFn: syncMetadata,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
    },
  })

  const exportMutation = useMutation({
    mutationFn: exportNamedClips,
    onSuccess: async (result) => {
      setExportResult(result)
      await queryClient.invalidateQueries({ queryKey: ['export-progress'] })
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
    },
  })

  const trimMutation = useMutation({
    mutationFn: trimClip,
    onSuccess: async (result) => {
      setTrimMode(false)
      setTrimPreviewing(false)
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
      window.alert(`A vágás elkészült. Új hossz: ${formatSeconds(result.outputDurationSeconds)}`)
    },
  })

  const totalPages = workspace ? Math.ceil(workspace.totalClipsInFolder / CLIPS_PER_PAGE) : 1

  const busy =
    workspaceQuery.isLoading ||
    saveSettingsMutation.isPending ||
    saveAnnotationMutation.isPending ||
    clearAnnotationMutation.isPending ||
    deleteClipMutation.isPending ||
    trimMutation.isPending ||
    exportMutation.isPending ||
    exportProgress?.isRunning === true

  const exportMessages = exportResult?.messages ?? []

  const canForceExport =
    !!workspace?.settings.exportRootPath && (workspace?.readyClipCount ?? 0) > 0 && !exportMutation.isPending && !exportProgress?.isRunning

  function handleFolderOpen(relativePath: string | null) {
    pendingScrollRestoreRef.current = window.scrollY
    setContextMenu(null)

    startTransition(() => {
      setCurrentFolder(relativePath)
    })
  }

  function handleSelectAdjacentClip(direction: -1 | 1) {
    if (!workspace || currentClipIndex < 0) {
      return
    }

    const nextClip = workspace.clips[currentClipIndex + direction]
    if (!nextClip) {
      return
    }

    setContextMenu(null)
    pendingAutoplayRef.current = true
    setSelectedClipPath(nextClip.relativePath)
  }

  function preventButtonFocusScroll(event: MouseEvent<HTMLButtonElement>) {
    event.preventDefault()
  }

  function handleRefresh() {
    setContextMenu(null)
    queryClient.invalidateQueries({ queryKey: ['workspace'] })
  }

  function handleClipDoubleClick(relativePath: string) {
    setContextMenu(null)
    setSelectedClipPath(relativePath)
    window.scrollTo({
      top: 0,
      left: 0,
      behavior: 'smooth',
    })
  }

  function handleClipContextMenu(event: MouseEvent<HTMLButtonElement>, clip: ClipItemDto) {
    event.preventDefault()

    const padding = 12
    const menuWidth = 196
    const menuHeight = 116
    const x = Math.min(event.clientX, window.innerWidth - menuWidth - padding)
    const y = Math.min(event.clientY, window.innerHeight - menuHeight - padding)

    setSelectedClipPath(clip.relativePath)
    setContextMenu({
      clip,
      x: Math.max(padding, x),
      y: Math.max(padding, y),
    })
  }

  async function handleSaveName() {
    if (!selectedClip || !pendingName.trim()) {
      return
    }

    await saveAnnotationMutation.mutateAsync({
      relativePath: selectedClip.relativePath,
      customName: pendingName.trim(),
      uploaderTagId: uploaderTagId || null,
      subjectTagId: subjectTagId || null,
    })
  }

  async function handleClearName() {
    if (!selectedClip) {
      return
    }

    await clearAnnotationMutation.mutateAsync(selectedClip.relativePath)
  }

  async function handleSaveSettings() {
    await saveSettingsMutation.mutateAsync(draftSettings)
  }

  async function handleExport(forceLocalExport = false) {
    await exportMutation.mutateAsync({ 
      forceLocalExport,
      uploaderTagId: uploaderTagId || null,
    })
  }

  async function handleSync() {
    await syncMetadataMutation.mutateAsync()
  }

  async function handleRenameClip() {
    const clip = contextMenu?.clip
    if (!clip) {
      return
    }

    setContextMenu(null)
    const currentClipName = clip.assignedName ?? clip.defaultDisplayName
    const nextName = window.prompt('Új klipnév', currentClipName)

    if (nextName === null) {
      return
    }

    const trimmedName = nextName.trim()
    if (!trimmedName || trimmedName === currentClipName) {
      return
    }

    try {
      if (trimmedName === clip.defaultDisplayName && clip.assignedName) {
        await clearAnnotationMutation.mutateAsync(clip.relativePath)
        return
      }

      await saveAnnotationMutation.mutateAsync({
        relativePath: clip.relativePath,
        customName: trimmedName,
      })
    } catch (error) {
      window.alert(error instanceof Error ? error.message : 'Nem sikerült átnevezni a klipet.')
    }
  }

  async function confirmAndDeleteClip(clip: ClipItemDto) {
    setContextMenu(null)
    const confirmed = window.confirm(`Biztosan törlöd ezt a klipet?\n\n${clip.fileName}`)
    if (!confirmed) {
      return
    }

    const deletedClipIndex = workspace?.clips.findIndex(
      (candidate) => candidate.relativePath === clip.relativePath,
    ) ?? -1
    const leftNeighbor = deletedClipIndex > 0 ? workspace?.clips[deletedClipIndex - 1] : null
    const rightNeighbor =
      deletedClipIndex >= 0 ? workspace?.clips[deletedClipIndex + 1] ?? null : null

    pendingDeletedSelectionRef.current =
      leftNeighbor?.relativePath ?? rightNeighbor?.relativePath ?? null

    try {
      await deleteClipMutation.mutateAsync(clip.relativePath)
    } catch (error) {
      pendingDeletedSelectionRef.current = undefined
      window.alert(error instanceof Error ? error.message : 'Nem sikerült törölni a klipet.')
    }
  }

  async function handleDeleteClip() {
    const clip = contextMenu?.clip
    if (!clip) {
      return
    }

    await confirmAndDeleteClip(clip)
  }

  async function handleDeleteSelectedClip() {
    if (!selectedClip) {
      return
    }

    await confirmAndDeleteClip(selectedClip)
  }

  function handleVideoMetadataLoaded() {
    const duration = videoElementRef.current?.duration ?? 0
    if (!Number.isFinite(duration) || duration <= 0) return
    setTrimDuration(duration)
    setTrimEnd((current) => current > 0 && current <= duration ? current : duration)
  }

  function handleVideoTimeUpdate() {
    const video = videoElementRef.current
    if (!video) return
    const current = video.currentTime
    setPlaybackSeconds(current)

    if (!trimPreviewing) return
    if (middleCutEnabled && current >= middleCutStart && current < middleCutEnd) {
      video.currentTime = middleCutEnd
      return
    }
    if (current >= trimEnd) {
      video.pause()
      video.currentTime = trimStart
      setTrimPreviewing(false)
    }
  }

  function handleStartTrim() {
    const video = videoElementRef.current
    const duration = video?.duration ?? trimDuration
    if (!Number.isFinite(duration) || duration <= 0) {
      window.alert('A videó hossza még nem olvasható. Várj egy pillanatot, majd próbáld újra.')
      return
    }

    video?.pause()
    if (video) video.currentTime = 0
    setTrimDuration(duration)
    setTrimStart(0)
    setTrimEnd(duration)
    setMiddleCutEnabled(false)
    setMiddleCutStart(duration * 0.4)
    setMiddleCutEnd(duration * 0.6)
    setPlaybackSeconds(0)
    setTrimPreviewing(false)
    setTrimMode(true)
  }

  function seekVideo(value: number) {
    const video = videoElementRef.current
    const next = clamp(value, 0, trimDuration)
    if (video) video.currentTime = next
    setPlaybackSeconds(next)
  }

  function setStartFromPlayer() {
    const next = clamp(playbackSeconds, 0, Math.max(0, trimEnd - 0.2))
    setTrimStart(next)
  }

  function setEndFromPlayer() {
    const next = clamp(playbackSeconds, Math.min(trimDuration, trimStart + 0.2), trimDuration)
    setTrimEnd(next)
  }

  function toggleMiddleCut(enabled: boolean) {
    setMiddleCutEnabled(enabled)
    if (!enabled) return
    const span = trimEnd - trimStart
    setMiddleCutStart(trimStart + span * 0.4)
    setMiddleCutEnd(trimStart + span * 0.6)
  }

  async function handlePreviewTrim() {
    const video = videoElementRef.current
    if (!video) return
    video.currentTime = trimStart
    setPlaybackSeconds(trimStart)
    setTrimPreviewing(true)
    try {
      await video.play()
    } catch {
      setTrimPreviewing(false)
    }
  }

  async function handleSaveTrim() {
    if (!selectedClip || !trimIsValid) return
    const confirmed = window.confirm(
      `Az eredeti videó helyére a megvágott változat kerül.\n\n` +
      `Eredeti hossz: ${formatSeconds(trimDuration)}\n` +
      `Új hossz: ${formatSeconds(trimOutputDuration)}\n\nFolytatod?`,
    )
    if (!confirmed) return

    videoElementRef.current?.pause()
    setTrimPreviewing(false)
    try {
      await trimMutation.mutateAsync({
        relativePath: selectedClip.relativePath,
        keepStartSeconds: trimStart,
        keepEndSeconds: trimEnd,
        removeMiddleStartSeconds: middleCutEnabled ? middleCutStart : null,
        removeMiddleEndSeconds: middleCutEnabled ? middleCutEnd : null,
      })
    } catch (error) {
      window.alert(error instanceof Error ? error.message : 'Nem sikerült megvágni a videót.')
    }
  }

  const middleCutIsValid = !middleCutEnabled || (
    middleCutStart > trimStart &&
    middleCutEnd > middleCutStart &&
    middleCutEnd < trimEnd &&
    middleCutEnd - middleCutStart >= 0.1
  )
  const trimOutputDuration = Math.max(
    0,
    trimEnd - trimStart - (middleCutEnabled ? middleCutEnd - middleCutStart : 0),
  )
  const trimIsValid =
    trimDuration > 0 &&
    trimStart >= 0 &&
    trimEnd <= trimDuration + 0.01 &&
    trimEnd - trimStart >= 0.2 &&
    trimOutputDuration >= 0.2 &&
    middleCutIsValid
  const timelinePercent = (value: number) =>
    trimDuration > 0 ? clamp((value / trimDuration) * 100, 0, 100) : 0

  return (
    <div className="app-shell">
      <div className="backdrop backdrop-one" />
      <div className="backdrop backdrop-two" />

      <main className="layout">
        <header className="topbar card">
          <div className="topbar-copy">
            <p className="eyebrow">Klipper Web</p>
            <h1>Videóközpontú klipválogató</h1>
            <p className="hero-copy">
              A lejátszás van középen, a render workflow mellette fut, a könyvtár pedig egyetlen
              gyorsan pásztázható nézetben marad alatta.
            </p>
          </div>

          <div className="topbar-actions">
            <div className="topbar-status">
              <span>Állapot</span>
              <strong>{workspace?.statusMessage ?? 'Betöltés...'}</strong>
            </div>
            <button className="secondary-button" onClick={handleSync} disabled={busy || syncMetadataMutation.isPending}>
              {syncMetadataMutation.isPending ? 'Szinkronizálás...' : 'Szinkronizálás'}
            </button>
            <button className="secondary-button" onClick={handleRefresh} disabled={busy}>
              Frissítés
            </button>
            <button
              className="ghost-button"
              onClick={() =>
                setScreenMode((currentMode) =>
                  currentMode === 'workspace' ? 'settings' : 'workspace',
                )
              }
            >
              {screenMode === 'workspace' ? 'Beállítások' : 'Vissza a nézőhöz'}
            </button>
          </div>
        </header>

        {screenMode === 'settings' ? (
          <section className="settings-layout card">
            <div className="settings-hero">
              <div>
                <p className="eyebrow">Beállítások</p>
                <h2>Helyi mappák és export célpontok</h2>
                <p className="muted">
                  Itt tudod átállítani az OBS forrásmappát, az export könyvtárat és a hash
                  ellenőrző API címet. Mentés után visszavisz a klipnéző nézetre.
                </p>
              </div>

              <div className="settings-actions">
                <button className="secondary-button" onClick={() => setScreenMode('workspace')}>
                  Mégse
                </button>
                <button
                  className="primary-button"
                  onClick={handleSaveSettings}
                  disabled={saveSettingsMutation.isPending}
                >
                  Mentés és vissza
                </button>
              </div>
            </div>

            <div className="settings-grid">
              <article className="settings-form">
                <label className="field">
                  <span>OBS forrásmappa</span>
                  <input
                    value={draftSettings.sourceRootPath}
                    onChange={(event) =>
                      setDraftSettings((current) => ({
                        ...current,
                        sourceRootPath: event.target.value,
                      }))
                    }
                    placeholder="/mnt/obs/replays"
                  />
                </label>

                <label className="field">
                  <span>Export mappa</span>
                  <input
                    value={draftSettings.exportRootPath}
                    onChange={(event) =>
                      setDraftSettings((current) => ({
                        ...current,
                        exportRootPath: event.target.value,
                      }))
                    }
                    placeholder="/mnt/exports"
                  />
                </label>

                <label className="field">
                  <span>Hash API URL</span>
                  <input
                    value={draftSettings.serverUrl}
                    onChange={(event) =>
                      setDraftSettings((current) => ({
                        ...current,
                        serverUrl: event.target.value,
                      }))
                    }
                    placeholder="http://api.umkgl.online:3000"
                  />
                </label>
              </article>

              <aside className="settings-summary">
                <div className="info-card">
                  <span>Aktuális mappa</span>
                  <strong>{workspace?.currentFolderLabel ?? 'OBS root'}</strong>
                </div>
                <div className="info-card">
                  <span>Render lista</span>
                  <strong>{workspace?.readyClipLabel ?? '0 klip készen áll renderelésre'}</strong>
                </div>
                <div className="info-card">
                  <span>Utolsó állapot</span>
                  <strong>{workspace?.statusMessage ?? 'Még nincs adat.'}</strong>
                </div>
              </aside>
            </div>
          </section>
        ) : (
          <>
            <section className="workspace-grid">
              <article className="player-panel card">
                <div className="section-heading">
                  <div>
                    <p className="eyebrow">Lejátszó</p>
                    <h2>{selectedClip?.displayName ?? 'Válassz egy klipet'}</h2>
                  </div>
                  {selectedClip ? (
                    <div className="section-heading-actions">
                      <button
                        className="secondary-button trim-open-button"
                        onClick={handleStartTrim}
                        disabled={busy || trimDuration <= 0}
                      >
                        ✂ Vágás
                      </button>
                      <div className="inline-badge">{selectedClip.fileName}</div>
                    </div>
                  ) : null}
                </div>

                {selectedClip ? (
                  <>
                    <div className="player-stage">
                      <button
                        className="player-nav player-nav-left"
                        onMouseDown={preventButtonFocusScroll}
                        onClick={() => handleSelectAdjacentClip(-1)}
                        disabled={!hasPreviousClip || trimMode}
                        aria-label="Előző videó"
                      >
                        <span>&#8249;</span>
                      </button>

                      <div className="video-frame video-frame-large">
                        <video
                          ref={videoElementRef}
                          key={`${selectedClip.relativePath}:${selectedClip.modifiedAtUtc}`}
                          src={selectedClip.streamUrl}
                          controls
                          preload="metadata"
                          onLoadedMetadata={handleVideoMetadataLoaded}
                          onTimeUpdate={handleVideoTimeUpdate}
                          onEnded={() => setTrimPreviewing(false)}
                        />
                      </div>

                      <button
                        className="player-nav player-nav-right"
                        onMouseDown={preventButtonFocusScroll}
                        onClick={() => handleSelectAdjacentClip(1)}
                        disabled={!hasNextClip || trimMode}
                        aria-label="Következő videó"
                      >
                        <span>&#8250;</span>
                      </button>
                    </div>

                    {trimMode ? (
                      <div className="trim-editor card">
                        <div className="trim-editor-header">
                          <div>
                            <p className="eyebrow">Vágó</p>
                            <h3>{selectedClip.displayName}</h3>
                            <p className="muted">
                              A piros részek törlődnek. Az eredeti csak a sikeres feldolgozás végén lesz lecserélve.
                            </p>
                          </div>
                          <div className="trim-duration-summary">
                            <span>Eredeti: {formatSeconds(trimDuration)}</span>
                            <strong>Új hossz: {formatSeconds(trimOutputDuration)}</strong>
                          </div>
                        </div>

                        <div className="trim-timeline" aria-label="Vágási idővonal">
                          <div className="trim-removed" style={{ left: 0, width: `${timelinePercent(trimStart)}%` }} />
                          <div
                            className="trim-kept"
                            style={{
                              left: `${timelinePercent(trimStart)}%`,
                              width: `${timelinePercent(trimEnd) - timelinePercent(trimStart)}%`,
                            }}
                          />
                          {middleCutEnabled ? (
                            <div
                              className="trim-removed trim-removed-middle"
                              style={{
                                left: `${timelinePercent(middleCutStart)}%`,
                                width: `${timelinePercent(middleCutEnd) - timelinePercent(middleCutStart)}%`,
                              }}
                            />
                          ) : null}
                          <div
                            className="trim-removed"
                            style={{ left: `${timelinePercent(trimEnd)}%`, right: 0 }}
                          />
                          <div className="trim-playhead" style={{ left: `${timelinePercent(playbackSeconds)}%` }} />
                        </div>

                        <div className="trim-grid">
                          <section className="trim-control-card">
                            <div className="trim-control-heading">
                              <strong>Kezdés</strong>
                              <span>{formatSeconds(trimStart)}</span>
                            </div>
                            <input
                              type="range"
                              min={0}
                              max={Math.max(0, trimEnd - 0.2)}
                              step={0.1}
                              value={trimStart}
                              onChange={(event) => {
                                const value = Number(event.target.value)
                                setTrimStart(value)
                                seekVideo(value)
                              }}
                            />
                            <button className="secondary-button" onClick={setStartFromPlayer}>
                              Kezdés a lejátszó helyén ({formatSeconds(playbackSeconds)})
                            </button>
                          </section>

                          <section className="trim-control-card">
                            <div className="trim-control-heading">
                              <strong>Befejezés</strong>
                              <span>{formatSeconds(trimEnd)}</span>
                            </div>
                            <input
                              type="range"
                              min={Math.min(trimDuration, trimStart + 0.2)}
                              max={trimDuration}
                              step={0.1}
                              value={trimEnd}
                              onChange={(event) => {
                                const value = Number(event.target.value)
                                setTrimEnd(value)
                                seekVideo(value)
                              }}
                            />
                            <button className="secondary-button" onClick={setEndFromPlayer}>
                              Vége a lejátszó helyén ({formatSeconds(playbackSeconds)})
                            </button>
                          </section>
                        </div>

                        <section className="trim-middle-card">
                          <label className="trim-checkbox">
                            <input
                              type="checkbox"
                              checked={middleCutEnabled}
                              onChange={(event) => toggleMiddleCut(event.target.checked)}
                            />
                            <span>Középső rész kivágása is</span>
                          </label>
                          {middleCutEnabled ? (
                            <div className="trim-grid trim-middle-controls">
                              <label>
                                <span>Kivágás eleje: {formatSeconds(middleCutStart)}</span>
                                <input
                                  type="range"
                                  min={trimStart + 0.1}
                                  max={Math.max(trimStart + 0.1, middleCutEnd - 0.1)}
                                  step={0.1}
                                  value={middleCutStart}
                                  onChange={(event) => {
                                    const value = Number(event.target.value)
                                    setMiddleCutStart(value)
                                    seekVideo(value)
                                  }}
                                />
                                <button
                                  className="secondary-button"
                                  onClick={() => setMiddleCutStart(clamp(playbackSeconds, trimStart + 0.1, middleCutEnd - 0.1))}
                                >
                                  Eleje a lejátszó helyén
                                </button>
                              </label>
                              <label>
                                <span>Kivágás vége: {formatSeconds(middleCutEnd)}</span>
                                <input
                                  type="range"
                                  min={Math.min(trimEnd - 0.1, middleCutStart + 0.1)}
                                  max={trimEnd - 0.1}
                                  step={0.1}
                                  value={middleCutEnd}
                                  onChange={(event) => {
                                    const value = Number(event.target.value)
                                    setMiddleCutEnd(value)
                                    seekVideo(value)
                                  }}
                                />
                                <button
                                  className="secondary-button"
                                  onClick={() => setMiddleCutEnd(clamp(playbackSeconds, middleCutStart + 0.1, trimEnd - 0.1))}
                                >
                                  Vége a lejátszó helyén
                                </button>
                              </label>
                            </div>
                          ) : null}
                        </section>

                        <div className="trim-actions">
                          <button
                            className="secondary-button"
                            onClick={handlePreviewTrim}
                            disabled={!trimIsValid || trimMutation.isPending}
                          >
                            {trimPreviewing ? 'Előnézet fut…' : 'Vágás előnézete'}
                          </button>
                          <button
                            className="ghost-button"
                            onClick={() => {
                              videoElementRef.current?.pause()
                              setTrimPreviewing(false)
                              setTrimMode(false)
                            }}
                            disabled={trimMutation.isPending}
                          >
                            Mégse
                          </button>
                          <button
                            className="primary-button"
                            onClick={handleSaveTrim}
                            disabled={!trimIsValid || trimMutation.isPending}
                          >
                            {trimMutation.isPending ? 'Videó feldolgozása…' : 'Vágás mentése az eredetire'}
                          </button>
                        </div>
                      </div>
                    ) : (
                    <div className="player-footer-unified card" style={{ padding: '24px 24px 80px 24px', marginTop: '18px', display: 'flex', flexDirection: 'column', gap: '24px', overflow: 'visible' }}>
                      <div className="preview-header" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start' }}>
                        <div>
                          <h3 style={{ margin: 0, fontSize: '1.55rem' }}>{selectedClip.displayName}</h3>
                          <p style={{ margin: '4px 0 0 0', color: 'var(--text-soft)' }}>{selectedClip.fileName}</p>
                        </div>
                        <div style={{ display: 'flex', gap: '16px', color: 'var(--text-soft)', fontSize: '0.9rem' }}>
                          <span>{formatDateTime(selectedClip.modifiedAtUtc)}</span>
                          <span>{formatBytes(selectedClip.sizeBytes)}</span>
                          <span>{selectedClip.directoryRelativePath}</span>
                        </div>
                      </div>
                      
                      <div className="controls-row" style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1.2fr', gap: '24px', alignItems: 'end' }}>
                        <label className="field">
                          <span style={{ fontSize: '12px', textTransform: 'uppercase', color: 'var(--warm)', fontWeight: 700, letterSpacing: '0.1em', marginBottom: '8px', display: 'block' }}>Feltöltő</span>
                          <select 
                            value={uploaderTagId} 
                            onChange={(e) => setUploaderTagId(Number(e.target.value) || '')}
                            style={{ width: '100%', padding: '12px 16px', fontSize: '15px', borderRadius: '8px', background: 'rgba(255,255,255,0.05)', border: '1px solid rgba(255,255,255,0.1)', color: 'var(--text)', outline: 'none', cursor: 'pointer', colorScheme: 'dark', transition: 'border-color 0.2s' }}
                          >
                            <option value="">Válassz feltöltőt...</option>
                            {tags
                              .filter((t: any) => HungarianNames.includes(t.name))
                              .map((t: any) => <option key={t.id} value={t.id} style={{ background: '#1e1e1e', color: '#fff' }}>{t.name}</option>)}
                          </select>
                        </label>
                        <label className="field">
                          <span style={{ fontSize: '12px', textTransform: 'uppercase', color: 'var(--warm)', fontWeight: 700, letterSpacing: '0.1em', marginBottom: '8px', display: 'block' }}>Tárgy</span>
                          <select 
                            value={subjectTagId} 
                            onChange={(e) => setSubjectTagId(Number(e.target.value) || '')}
                            style={{ width: '100%', padding: '12px 16px', fontSize: '15px', borderRadius: '8px', background: 'rgba(255,255,255,0.05)', border: '1px solid rgba(255,255,255,0.1)', color: 'var(--text)', outline: 'none', cursor: 'pointer', colorScheme: 'dark', transition: 'border-color 0.2s' }}
                          >
                            <option value="">Válassz tárgyat...</option>
                            {tags
                              .filter((t: any) => !HungarianNames.includes(t.name))
                              .map((t: any) => <option key={t.id} value={t.id} style={{ background: '#1e1e1e', color: '#fff' }}>{t.name}</option>)}
                          </select>
                        </label>
                        <label className="field">
                          <span style={{ fontSize: '12px', textTransform: 'uppercase', color: 'var(--warm)', fontWeight: 700, letterSpacing: '0.1em', marginBottom: '8px', display: 'block' }}>Végleges név</span>
                          <div style={{ display: 'flex', gap: '8px' }}>
                            <input
                              value={pendingName}
                              onChange={(event) => setPendingName(event.target.value)}
                              placeholder="clutch-1v3-inferno"
                              style={{ flex: 1, padding: '12px 16px', fontSize: '15px', borderRadius: '8px', background: 'rgba(255,255,255,0.05)', border: '1px solid rgba(255,255,255,0.1)', color: 'var(--text)', outline: 'none' }}
                            />
                            <button
                              className="primary-button"
                              onClick={handleSaveName}
                              disabled={!pendingName.trim() || saveAnnotationMutation.isPending}
                              style={{ whiteSpace: 'nowrap' }}
                            >
                              Mentés
                            </button>
                          </div>
                        </label>
                      </div>

                      <div className="action-row" style={{ display: 'flex', justifyContent: 'flex-end', gap: '12px' }}>
                          <button
                            className="secondary-button"
                            onClick={handleClearName}
                            disabled={!selectedClip.assignedName || clearAnnotationMutation.isPending}
                          >
                            Név törlése
                          </button>
                          <button
                            className="ghost-button"
                            onClick={handleDeleteSelectedClip}
                            disabled={deleteClipMutation.isPending}
                          >
                            Törlés
                          </button>
                      </div>
                    </div>
                    )}
                  </>
                ) : (
                  <div className="empty-state empty-state-large">
                    <strong>Nincs kiválasztott klip</strong>
                    <p>Válassz videót az alsó könyvtárból, és itt azonnal elindulhat az előnézet.</p>
                  </div>
                )}
              </article>

              <aside className="render-panel card">
                <div className="section-heading">
                  <div>
                    <p className="eyebrow">Render</p>
                    <h2>Export vezérlés és állapot</h2>
                  </div>
                </div>

                <div className="info-stack">
                  <div className="info-card">
                    <span>Aktuális mappa</span>
                    <strong>{workspace?.currentFolderLabel ?? 'OBS root'}</strong>
                  </div>
                  <div className="info-card">
                    <span>Klip a mappában</span>
                    <strong>{workspace?.clips.length ?? 0}</strong>
                  </div>
                  <div className="info-card">
                    <span>Render lista</span>
                    <strong>{workspace?.readyClipLabel ?? '0 klip készen áll renderelésre'}</strong>
                  </div>
                  <div className="info-card">
                    <span>Export cél</span>
                    <strong>{workspace?.settings.exportRootPath || 'Nincs beállítva'}</strong>
                  </div>
                </div>

                <div className="render-status-box">
                  <span className="mini-label">Folyamatállapot</span>
                  <p>{exportProgress?.isRunning ? exportProgress.message : (workspace?.statusMessage ?? 'Betöltés...')}</p>
                  <div className="render-progress-row">
                    <div
                      className={`render-progress-track ${exportProgress?.isRunning ? 'active' : ''}`}
                      role="progressbar"
                      aria-label="Renderelés állapota"
                      aria-valuemin={0}
                      aria-valuemax={100}
                      aria-valuenow={exportProgress?.percent ?? 0}
                    >
                      <div
                        className="render-progress-fill"
                        style={{ width: `${exportProgress?.percent ?? 0}%` }}
                      />
                    </div>
                    <strong>{exportProgress?.percent ?? 0}%</strong>
                  </div>
                  {exportProgress?.isRunning && exportProgress.total > 0 ? (
                    <span className="progress-detail">
                      {exportProgress.completed}/{exportProgress.total} kész
                    </span>
                  ) : null}
                </div>

                <div className="render-actions render-actions-vertical">
                  <button
                    className="primary-button"
                    onClick={() => handleExport(false)}
                    disabled={!workspace?.canExportNamedClips || exportMutation.isPending || exportProgress?.isRunning}
                  >
                    {exportProgress?.isRunning ? 'Folyamatban…' : 'Renderelés indítása'}
                  </button>
                  <button
                    className="secondary-button"
                    onClick={() => handleExport(true)}
                    disabled={!canForceExport}
                  >
                    Kényszerített export
                  </button>
                  <button className="secondary-button" onClick={handleRefresh} disabled={busy}>
                    Könyvtár frissítése
                  </button>
                </div>

                {exportResult ? (
                  <div className="export-summary">
                    <strong>
                      {exportResult.exportedCount} export, {exportResult.uploadedCount} feltöltés, {exportResult.alreadyUploadedCount} kihagyás,
                      {` ${exportResult.failedCount}`} hiba
                    </strong>
                    <p>{exportResult.finalExportRootPath}</p>
                    {exportMessages.length > 0 ? (
                      <ul className="message-list">
                        {exportMessages.map((message, index) => (
                          <li key={index}>{message}</li>
                        ))}
                      </ul>
                    ) : null}
                  </div>
                ) : null}
              </aside>
            </section>

            <section className="library-panel card">
              <div className="section-heading library-header">
                <div>
                  <p className="eyebrow">Könyvtár</p>
                  <h2>Videók és mappák</h2>
                  <p className="muted">
                    Az alsó sávból váltasz mappát, a kártyákból pedig azonnal a felső lejátszóba
                    küldheted a kiválasztott klipet.
                  </p>
                </div>

                <div className="library-tools">
                  <div className="inline-badge">{workspace?.currentFolderLabel ?? 'OBS root'}</div>
                  <button
                    className="ghost-button"
                    onMouseDown={preventButtonFocusScroll}
                    onClick={() => handleFolderOpen(workspace?.parentFolderRelativePath ?? null)}
                    disabled={!workspace?.canNavigateUp}
                  >
                    Egy szinttel feljebb
                  </button>
                </div>
              </div>

              <div className="folder-strip">
                <button
                  className={`folder-chip ${!currentFolder ? 'active' : ''}`}
                  onMouseDown={preventButtonFocusScroll}
                  onClick={() => handleFolderOpen(null)}
                >
                  OBS root
                </button>
                <button
                  className={`folder-chip ${currentFolder === allFoldersToken ? 'active' : ''}`}
                  onMouseDown={preventButtonFocusScroll}
                  onClick={() => handleFolderOpen(allFoldersToken)}
                >
                  Összes
                </button>
                {workspace?.folders.map((folder) => (
                  <button
                    key={folder.relativePath}
                    className={`folder-chip ${currentFolder === folder.relativePath ? 'active' : ''}`}
                    onMouseDown={preventButtonFocusScroll}
                    onClick={() => handleFolderOpen(folder.relativePath)}
                  >
                    {folder.name}
                  </button>
                ))}
              </div>

              {workspaceQuery.isError ? (
                <div className="empty-state">
                  <strong>Betöltési hiba</strong>
                  <p>
                    {workspaceQuery.error instanceof Error
                      ? workspaceQuery.error.message
                      : 'Ismeretlen hiba.'}
                  </p>
                </div>
              ) : null}

              {workspaceQuery.isLoading && !workspace ? (
                <div className="empty-state">
                  <strong>Betöltés folyamatban</strong>
                  <p>A Klipper Web most olvassa be a forrásmappát és a klipeket.</p>
                </div>
              ) : null}

              {!workspaceQuery.isError && workspace && !workspace.sourceRootAvailable ? (
                <div className="empty-state">
                  <strong>Forrásmappa szükséges</strong>
                  <p>{workspace.statusMessage}</p>
                </div>
              ) : null}

              <div className="clip-grid">
                {workspace?.clips.map((clip) => (
                  <button
                    key={clip.relativePath}
                    className={`clip-card ${selectedClip?.relativePath === clip.relativePath ? 'selected' : ''}`}
                    onMouseDown={preventButtonFocusScroll}
                    onClick={() => {
                      setContextMenu(null)
                      setSelectedClipPath(clip.relativePath)
                    }}
                    onDoubleClick={() => handleClipDoubleClick(clip.relativePath)}
                    onContextMenu={(event) => handleClipContextMenu(event, clip)}
                  >
                    <div className="thumb-frame">
                      <img src={clip.thumbnailUrl} alt={clip.displayName} loading="lazy" />
                      <span className={`status-dot ${clip.assignedName ? 'ready' : ''}`} />
                    </div>

                    <div className="clip-meta">
                      <strong>{clip.displayName}</strong>
                      <span>{formatDateTime(clip.modifiedAtUtc)}</span>
                      <span>{clip.directoryRelativePath}</span>
                    </div>
                  </button>
                ))}
              </div>

              {totalPages > 1 ? (
                <div style={{ display: 'flex', justifyContent: 'center', gap: '8px', padding: '24px 0' }}>
                  <button 
                    className="secondary-button" 
                    disabled={currentPage === 1} 
                    onClick={() => setCurrentPage(p => Math.max(1, p - 1))}
                  >
                    Előző
                  </button>
                  <span style={{ display: 'flex', alignItems: 'center', margin: '0 12px', color: 'var(--text-soft)' }}>
                    {currentPage} / {totalPages}
                  </span>
                  <button 
                    className="secondary-button" 
                    disabled={currentPage === totalPages} 
                    onClick={() => setCurrentPage(p => Math.min(totalPages, p + 1))}
                  >
                    Következő
                  </button>
                </div>
              ) : null}
            </section>
          </>
        )}
      </main>

      {contextMenu ? (
        <div
          ref={contextMenuRef}
          className="clip-context-menu card"
          style={{ top: contextMenu.y, left: contextMenu.x }}
          role="menu"
        >
          <button
            className="clip-context-action"
            onClick={handleRenameClip}
            disabled={
              saveAnnotationMutation.isPending ||
              clearAnnotationMutation.isPending ||
              deleteClipMutation.isPending
            }
            role="menuitem"
          >
            Átnevezés
          </button>
          <button
            className="clip-context-action clip-context-action-danger"
            onClick={handleDeleteClip}
            disabled={
              saveAnnotationMutation.isPending ||
              clearAnnotationMutation.isPending ||
              deleteClipMutation.isPending
            }
            role="menuitem"
          >
            Törlés
          </button>
        </div>
      ) : null}
    </div>
  )
}

export default App
