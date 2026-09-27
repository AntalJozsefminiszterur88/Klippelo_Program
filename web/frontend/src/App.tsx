import {
  startTransition,
  useCallback,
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
  fetchTags,
  fetchWorkspace,
  saveAnnotation,
  syncMetadata,
  trimClip,
  updateSettings,
} from './api/client'
import type { ClipItemDto, ExportOperationDto, SettingsDto } from './api/contracts'
import { ClipContextMenu } from './components/ClipContextMenu'
import { ClipLibrary } from './components/ClipLibrary'
import { ClipPlayerPanel } from './components/ClipPlayerPanel'
import { RenderPanel } from './components/RenderPanel'
import { SettingsPanel } from './components/SettingsPanel'
import { useSourceRootEvents } from './hooks/useSourceRootEvents'

type ScreenMode = 'workspace' | 'settings'
type ClipContextMenuState = {
  clip: ClipItemDto
  x: number
  y: number
}

const allFoldersToken = '__all__'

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
  const [draftSettings, setDraftSettings] = useState<SettingsDto>({
    sourceRootPath: '',
    exportRootPath: '',
    serverUrl: '',
  })
  const [exportResult, setExportResult] = useState<ExportOperationDto | null>(null)
  const [exportUploaderTagId, setExportUploaderTagId] = useState<number | ''>('')
  const [autoplayClipPath, setAutoplayClipPath] = useState<string | null>(null)
  const [trimMode, setTrimMode] = useState(false)
  const pendingScrollRestoreRef = useRef<number | null>(null)
  const contextMenuRef = useRef<HTMLDivElement | null>(null)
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



  useSourceRootEvents(() => {
    queryClient.invalidateQueries({ queryKey: ['workspace'] })
    setContextMenu(null)
  })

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
      return fetchTags(serverUrl)
    },
    enabled: !!workspace?.settings.serverUrl,
  })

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
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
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

  function handleFolderOpen(relativePath: string | null) {
    pendingScrollRestoreRef.current = window.scrollY
    setContextMenu(null)

    startTransition(() => {
      setCurrentPage(1)
      setCurrentFolder(relativePath)
    })
  }

  const handleSelectAdjacentClip = useCallback((direction: -1 | 1) => {
    if (!workspace || currentClipIndex < 0) {
      return
    }

    const nextClip = workspace.clips[currentClipIndex + direction]
    if (!nextClip) {
      return
    }

    setContextMenu(null)
    setAutoplayClipPath(nextClip.relativePath)
    setSelectedClipPath(nextClip.relativePath)
  }, [currentClipIndex, workspace])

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
    return () => window.removeEventListener('keydown', handleKeyDown)
  }, [handleSelectAdjacentClip, screenMode, trimMode])

  function handleRefresh() {
    setContextMenu(null)
    queryClient.invalidateQueries({ queryKey: ['workspace'] })
  }

  function handleToggleSettings() {
    if (screenMode === 'workspace') {
      if (workspace) {
        setDraftSettings(workspace.settings)
      }
      setScreenMode('settings')
      return
    }

    setScreenMode('workspace')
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

  async function handleSaveSettings() {
    await saveSettingsMutation.mutateAsync(draftSettings)
  }

  async function handleExport(forceLocalExport = false) {
    await exportMutation.mutateAsync({ 
      forceLocalExport,
      uploaderTagId: exportUploaderTagId || null,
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
              onClick={handleToggleSettings}
            >
              {screenMode === 'workspace' ? 'Beállítások' : 'Vissza a nézőhöz'}
            </button>
          </div>
        </header>

        {screenMode === 'settings' ? (
          <SettingsPanel
            settings={draftSettings}
            workspace={workspace}
            isSaving={saveSettingsMutation.isPending}
            onChange={setDraftSettings}
            onCancel={() => setScreenMode('workspace')}
            onSave={handleSaveSettings}
          />
        ) : (
          <>
            <section className="workspace-grid">
              <ClipPlayerPanel
                key={selectedClip?.streamUrl ?? 'empty'}
                clip={selectedClip}
                tags={tags}
                busy={busy}
                hasPreviousClip={hasPreviousClip}
                hasNextClip={hasNextClip}
                autoplay={autoplayClipPath === selectedClip?.relativePath}
                isSavingName={saveAnnotationMutation.isPending}
                isClearingName={clearAnnotationMutation.isPending}
                isDeleting={deleteClipMutation.isPending}
                isTrimming={trimMutation.isPending}
                onSelectAdjacent={handleSelectAdjacentClip}
                onSaveAnnotation={(request) => saveAnnotationMutation.mutateAsync(request)}
                onClearAnnotation={(relativePath) => clearAnnotationMutation.mutateAsync(relativePath)}
                onDelete={confirmAndDeleteClip}
                onTrim={(request) => trimMutation.mutateAsync(request)}
                onUploaderTagChange={setExportUploaderTagId}
                onTrimModeChange={setTrimMode}
              />
              <RenderPanel
                workspace={workspace}
                progress={exportProgress}
                result={exportResult}
                isExporting={exportMutation.isPending}
                busy={busy}
                onExport={(forceLocalExport) => void handleExport(forceLocalExport)}
                onRefresh={handleRefresh}
              />
            </section>

            <ClipLibrary
              workspace={workspace}
              currentFolder={currentFolder}
              allFoldersToken={allFoldersToken}
              selectedClipPath={selectedClip?.relativePath ?? null}
              currentPage={currentPage}
              totalPages={totalPages}
              isLoading={workspaceQuery.isLoading}
              error={workspaceQuery.error instanceof Error ? workspaceQuery.error : null}
              onFolderOpen={handleFolderOpen}
              onSelectClip={(relativePath) => {
                setContextMenu(null)
                setAutoplayClipPath(null)
                setSelectedClipPath(relativePath)
              }}
              onOpenClip={handleClipDoubleClick}
              onContextMenu={handleClipContextMenu}
              onPageChange={setCurrentPage}
            />
          </>
        )}
      </main>

      {contextMenu ? (
        <ClipContextMenu
          ref={contextMenuRef}
          x={contextMenu.x}
          y={contextMenu.y}
          disabled={
            saveAnnotationMutation.isPending ||
            clearAnnotationMutation.isPending ||
            deleteClipMutation.isPending
          }
          onRename={() => void handleRenameClip()}
          onDelete={() => void handleDeleteClip()}
        />
      ) : null}
    </div>
  )
}

export default App
