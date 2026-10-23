import {
  startTransition,
  useEffect,
  useRef,
  useState,
  type MouseEvent,
} from 'react'
import { useQueryClient } from '@tanstack/react-query'
import type { ClipItemDto, SettingsDto } from './api/contracts'
import { clipsPerPage, useWorkspaceQueries } from './hooks/useWorkspaceQueries'
import { useWorkspaceOperations } from './hooks/useWorkspaceOperations'
import { useClipContextMenu } from './hooks/useClipContextMenu'
import { useClipActions } from './hooks/useClipActions'
import { useClipNavigation } from './hooks/useClipNavigation'
import { ClipContextMenu } from './components/ClipContextMenu'
import { ClipLibrary } from './components/ClipLibrary'
import { ClipPlayerPanel } from './components/ClipPlayerPanel'
import { RenderPanel } from './components/RenderPanel'
import { SettingsPanel } from './components/SettingsPanel'
import { useSourceRootEvents } from './hooks/useSourceRootEvents'

type ScreenMode = 'workspace' | 'settings'
const allFoldersToken = '__all__'

function App() {
  const queryClient = useQueryClient()
  const [screenMode, setScreenMode] = useState<ScreenMode>('workspace')
  const [currentFolder, setCurrentFolder] = useState<string | null>(allFoldersToken)
  const [currentPage, setCurrentPage] = useState(1)
  const [draftSettings, setDraftSettings] = useState<SettingsDto>({
    sourceRootPath: '',
    exportRootPath: '',
    serverUrl: '',
  })
  const [exportUploaderTagId, setExportUploaderTagId] = useState<number | ''>('')
  const [trimMode, setTrimMode] = useState(false)
  const pendingScrollRestoreRef = useRef<number | null>(null)

  const { workspaceQuery, workspace, exportProgress, tags } = useWorkspaceQueries(currentFolder, currentPage)
  const { contextMenu, contextMenuRef, closeContextMenu, openContextMenu } = useClipContextMenu()
  const { selectedClip, setSelectedClipPath, autoplayClipPath, setAutoplayClipPath,
    pendingDeletedSelectionRef, hasPreviousClip, hasNextClip, handleSelectAdjacentClip,
  } = useClipNavigation(workspace, screenMode === 'workspace' && !trimMode, closeContextMenu)
  const { saveSettingsMutation, saveAnnotationMutation, clearAnnotationMutation, deleteClipMutation,
    syncMetadataMutation, exportMutation, cancelExportMutation, trimMutation, trimMessage, exportResult, setExportResult,
  } = useWorkspaceOperations(() => {
    setCurrentFolder(allFoldersToken)
    setScreenMode('workspace')
  })

  const { handleRenameClip, confirmAndDeleteClip, handleDeleteClip } = useClipActions({
    workspace, contextClip: contextMenu?.clip, closeContextMenu, pendingDeletedSelectionRef,
    saveAnnotation: saveAnnotationMutation.mutateAsync,
    clearAnnotation: clearAnnotationMutation.mutateAsync,
    deleteClip: deleteClipMutation.mutateAsync,
  })

  useSourceRootEvents(() => {
    queryClient.invalidateQueries({ queryKey: ['workspace'] })
    closeContextMenu()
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

  const totalPages = workspace ? Math.ceil(workspace.totalClipsInFolder / clipsPerPage) : 1

  const busy =
    workspaceQuery.isLoading ||
    saveSettingsMutation.isPending ||
    saveAnnotationMutation.isPending ||
    clearAnnotationMutation.isPending ||
    deleteClipMutation.isPending ||
    trimMutation.isPending ||
    syncMetadataMutation.isPending ||
    exportMutation.isPending ||
    exportProgress?.isRunning === true

  function handleFolderOpen(relativePath: string | null) {
    pendingScrollRestoreRef.current = window.scrollY
    closeContextMenu()

    startTransition(() => {
      setCurrentPage(1)
      setCurrentFolder(relativePath)
    })
  }

  function handleRefresh() {
    closeContextMenu()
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
    closeContextMenu()
    setSelectedClipPath(relativePath)
    window.scrollTo({
      top: 0,
      left: 0,
      behavior: 'smooth',
    })
  }

  function handleClipContextMenu(event: MouseEvent<HTMLButtonElement>, clip: ClipItemDto) {
    setSelectedClipPath(clip.relativePath)
    openContextMenu(event, clip)
  }

  async function handleSaveSettings() {
    await saveSettingsMutation.mutateAsync(draftSettings)
  }

  async function handleExport(forceLocalExport = false) {
    setExportResult(null)
    exportMutation.mutate({
      forceLocalExport,
      uploaderTagId: exportUploaderTagId || null,
    })
  }

  async function handleSync() {
    await syncMetadataMutation.mutateAsync()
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
            {trimMessage ? <p className="trim-feedback" role="status">{trimMessage}</p> : null}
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
                isCancelling={cancelExportMutation.isPending}
                busy={busy}
                onExport={(forceLocalExport) => void handleExport(forceLocalExport)}
                onCancel={() => cancelExportMutation.mutate()}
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
                closeContextMenu()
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
