import {
  startTransition,
  useEffect,
  useRef,
  useState,
  type MouseEvent,
} from 'react'
import { useQueryClient } from '@tanstack/react-query'
import type { CaptureStatusDto, ClipItemDto, MergeResultDto, SettingsDto } from './api/contracts'
import { clipsPerPage, useWorkspaceQueries } from './hooks/useWorkspaceQueries'
import { fetchFfmpegStatus, installFfmpeg, shareWithVatiVision } from './api/client'
import { useWorkspaceOperations } from './hooks/useWorkspaceOperations'
import { useClipContextMenu } from './hooks/useClipContextMenu'
import { useClipActions } from './hooks/useClipActions'
import { useClipNavigation } from './hooks/useClipNavigation'
import { ClipContextMenu } from './components/ClipContextMenu'
import { ClipLibrary } from './components/ClipLibrary'
import { ClipPlayerPanel } from './components/ClipPlayerPanel'
import { RenderPanel } from './components/RenderPanel'
import { SettingsPanel } from './components/SettingsPanel'
import { useClipMerge } from './hooks/useClipMerge'
import { ClipMergePanel } from './components/ClipMergePanel'
import { useSourceRootEvents } from './hooks/useSourceRootEvents'
import { useAutoSync } from './hooks/useAutoSync'
import { CaptureStatusBar } from './components/CaptureStatusBar'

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
    clipSourceMode: 'obs',
    obsOutputPath: '',
    keepRunningInBackgroundWhenObs: true,
    medalClipsJsonPath: '',
    medalSourceRootPath: '',
    activeUploaderProfile: '',
    uploaderProfiles: [],
  })
  const [captureStatus, setCaptureStatus] = useState<CaptureStatusDto | null>(null)
  const [exportUploaderTagId, setExportUploaderTagId] = useState<number | ''>('')
  const [trimMode, setTrimMode] = useState(false)
  const [vatiVisionBusy, setVatiVisionBusy] = useState(false)
  const [vatiVisionFeedback, setVatiVisionFeedback] = useState<{ ok: boolean; text: string } | null>(null)
  const [ffmpegPrompt, setFfmpegPrompt] = useState<{
    forceLocalExport: boolean
    installing: boolean
    error: string | null
  } | null>(null)
  const pendingScrollRestoreRef = useRef<number | null>(null)
  const onMergedRef = useRef<(result: MergeResultDto) => void>(() => {})
  const requestSyncRef = useRef<() => void>(() => {})
  const wasExportingRef = useRef(false)

  const { workspaceQuery, workspace, exportProgress, tags } = useWorkspaceQueries(currentFolder, currentPage)
  const { contextMenu, contextMenuRef, closeContextMenu, openContextMenu } = useClipContextMenu()
  const merge = useClipMerge((result) => onMergedRef.current(result), () => {})

  const { selectedClip, setSelectedClipPath, autoplayClipPath, setAutoplayClipPath,
    pendingDeletedSelectionRef, hasPreviousClip, hasNextClip, handleSelectAdjacentClip,
  } = useClipNavigation(workspace, screenMode === 'workspace' && !trimMode && !merge.active, closeContextMenu)

  useEffect(() => {
    onMergedRef.current = (result: MergeResultDto) => {
      pendingDeletedSelectionRef.current = result.relativePath
      requestSyncRef.current()
    }
  }, [pendingDeletedSelectionRef])
  const { saveSettingsMutation, saveAnnotationMutation, clearAnnotationMutation, deleteClipMutation,
    syncMetadataMutation, exportMutation, cancelExportMutation, trimMutation, revertTrimMutation, trimMessage, exportResult, setExportResult,
  } = useWorkspaceOperations(() => {
    setCurrentFolder(allFoldersToken)
    setScreenMode('workspace')
  }, () => requestSyncRef.current())

  // A szerver-szinkron magától fut: induláskor, minden művelet után, a fülre
  // visszatéréskor és kétpercenként. A gomb csak azonnali kézi indításra maradt.
  const requestSync = useAutoSync(
    !!workspace?.settings.serverUrl,
    syncMetadataMutation.isPending,
    syncMetadataMutation.mutate,
  )
  useEffect(() => {
    requestSyncRef.current = requestSync
  }, [requestSync])

  // A renderelés/feltöltés végén a szerveren új klipek vannak: szinkron.
  const exportRunning = exportProgress?.isRunning === true
  useEffect(() => {
    if (wasExportingRef.current && !exportRunning) requestSync()
    wasExportingRef.current = exportRunning
  }, [exportRunning, requestSync])

  const { handleRenameClip, confirmAndDeleteClip, handleDeleteClip } = useClipActions({
    workspace, contextClip: contextMenu?.clip, closeContextMenu, pendingDeletedSelectionRef,
    saveAnnotation: saveAnnotationMutation.mutateAsync,
    clearAnnotation: clearAnnotationMutation.mutateAsync,
    deleteClip: deleteClipMutation.mutateAsync,
  })

  useSourceRootEvents(() => {
    queryClient.invalidateQueries({ queryKey: ['workspace'] })
    closeContextMenu()
  }, setCaptureStatus)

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

  const totalPages = workspace ? Math.max(1, Math.ceil(workspace.totalClipsInFolder / clipsPerPage)) : 1
  const displayPage = workspace ? Math.min(currentPage, totalPages) : currentPage

  const busy =
    workspaceQuery.isLoading ||
    saveSettingsMutation.isPending ||
    saveAnnotationMutation.isPending ||
    clearAnnotationMutation.isPending ||
    deleteClipMutation.isPending ||
    trimMutation.isPending ||
    revertTrimMutation.isPending ||
    merge.working ||
    merge.preview.isFetching ||
    exportMutation.isPending ||
    exportProgress?.isRunning === true

  function handleFolderOpen(relativePath: string | null) {
    if (merge.working) return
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
    setFfmpegPrompt(null)
    try {
      const ffmpegStatus = await fetchFfmpegStatus()
      if (!ffmpegStatus.isAvailable) {
        setFfmpegPrompt({
          forceLocalExport,
          installing: false,
          error: null,
        })
        return
      }
    } catch {
      // Ha az állapotellenőrzés sikertelen, a normál export próbálkozás kezelje a hibát.
    }

    exportMutation.mutate({
      forceLocalExport,
      uploaderTagId: exportUploaderTagId || null,
    })
  }

  async function handleInstallFfmpegAndExport() {
    if (!ffmpegPrompt || ffmpegPrompt.installing) return
    const targetForceLocalExport = ffmpegPrompt.forceLocalExport
    setFfmpegPrompt({ forceLocalExport: targetForceLocalExport, installing: true, error: null })
    try {
      await installFfmpeg()
      await queryClient.invalidateQueries({ queryKey: ['system-info'] })
      setFfmpegPrompt(null)
      exportMutation.mutate({
        forceLocalExport: targetForceLocalExport,
        uploaderTagId: exportUploaderTagId || null,
      })
    } catch (error) {
      setFfmpegPrompt({
        forceLocalExport: targetForceLocalExport,
        installing: false,
        error: error instanceof Error ? error.message : 'Nem sikerült telepíteni az FFmpeg-et.',
      })
    }
  }

  const syncEnabled = !!workspace?.settings.serverUrl
  const lastSyncedAt = syncMetadataMutation.isSuccess && syncMetadataMutation.submittedAt
    ? new Intl.DateTimeFormat('hu-HU', { hour: '2-digit', minute: '2-digit' }).format(new Date(syncMetadataMutation.submittedAt))
    : null
  const syncNote = !syncEnabled
    ? 'nincs szerver beállítva'
    : syncMetadataMutation.isPending
      ? 'folyamatban…'
      : syncMetadataMutation.isError
        ? 'a szerver nem érhető el'
        : lastSyncedAt
          ? `automatikus · ${lastSyncedAt}`
          : 'automatikus'
  const syncTitle = syncMetadataMutation.isError
    ? `A szinkron nem sikerült: ${syncMetadataMutation.error instanceof Error ? syncMetadataMutation.error.message : 'ismeretlen hiba'}`
    : 'A szerverre már feltöltött klipek nevét és tagjeit húzza le. Magától fut induláskor, minden művelet után és kétpercenként; a gomb azonnal elindítja.'

  async function handleShareWithVatiVision() {
    if (vatiVisionBusy) return
    setVatiVisionBusy(true)
    setVatiVisionFeedback(null)
    try {
      const result = await shareWithVatiVision()
      setVatiVisionFeedback({ ok: true, text: result.message || 'VatiVision átváltva a Klippelő Program ablakra.' })
      window.setTimeout(() => {
        setVatiVisionFeedback((current) => (current?.ok ? null : current))
      }, 4500)
    } catch (error) {
      setVatiVisionFeedback({
        ok: false,
        text: error instanceof Error ? error.message : 'Nem sikerült elérni a VatiVision Pro-t.',
      })
    } finally {
      setVatiVisionBusy(false)
    }
  }

  return (
    <div className="app-shell">
      <div className="backdrop backdrop-one" />
      <div className="backdrop backdrop-two" />

      <main className="layout">
        <header className="topbar card">
          <div className="topbar-copy">
            <p className="eyebrow">Klippelő Program</p>
            <h1>Videóközpontú klipválogató</h1>
          </div>

          <div className="topbar-actions">
            <div className="topbar-status">
              <span>Állapot</span>
              <strong>{workspace?.statusMessage ?? 'Betöltés...'}</strong>
            </div>
            <button
              className={`secondary-button sync-button${syncMetadataMutation.isError ? ' has-error' : ''}`}
              onClick={() => requestSync()}
              disabled={!syncEnabled || syncMetadataMutation.isPending}
              title={syncTitle}
            >
              <span>Szinkronizálás</span>
              <small>{syncNote}</small>
            </button>
            <button className="secondary-button" onClick={handleRefresh} disabled={busy}>
              Frissítés
            </button>
            <button
              className="ghost-button"
              onClick={handleToggleSettings}
              disabled={busy}
            >
              {screenMode === 'workspace' ? 'Beállítások' : 'Vissza a nézőhöz'}
            </button>
            <button
              type="button"
              className={`vativision-share-button${vatiVisionFeedback ? (vatiVisionFeedback.ok ? ' is-success' : ' is-error') : ''}`}
              onClick={() => void handleShareWithVatiVision()}
              disabled={vatiVisionBusy}
              title={vatiVisionFeedback?.text ?? 'Átváltás VatiVision Pro közvetítésre (kép + hang)'}
              aria-label="Átváltás VatiVision Pro közvetítésre"
            >
              <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                <path d="M16 13l5.223 3.482a.5.5 0 0 0 .777-.416V7.87a.5.5 0 0 0-.752-.432L16 10.5" />
                <rect x="2" y="6" width="14" height="12" rx="2" />
              </svg>
            </button>
          </div>
        </header>

        <CaptureStatusBar status={captureStatus} />

        {vatiVisionFeedback ? (
          <p className={vatiVisionFeedback.ok ? 'trim-feedback' : 'merge-error'} role="status">
            {vatiVisionFeedback.text}
          </p>
        ) : null}

        {screenMode === 'settings' ? (
          <SettingsPanel
            settings={draftSettings}
            workspace={workspace}
            captureStatus={captureStatus}
            isSaving={saveSettingsMutation.isPending}
            onChange={setDraftSettings}
            onCancel={() => setScreenMode('workspace')}
            onSave={handleSaveSettings}
          />
        ) : (
          <>
            {trimMessage ? <p className="trim-feedback" role="status">{trimMessage}</p> : null}
            {(merge.message || merge.history.data) && <div className="merge-feedback" role="status">
              <div><p>{merge.message ?? `Legutóbbi összevonás: ${merge.history.data?.name}`}</p>
                {merge.history.data && <small>{merge.history.data.sourceCount} eredeti klip visszaállítható a program bezárásáig.</small>}</div>
              {merge.history.data && <button className="secondary-button" disabled={busy}
                onClick={() => merge.undo.mutate(merge.history.data!.id)}>{merge.undo.isPending ? 'Visszaállítás…' : '↶ Összevonás visszavonása'}</button>}
            </div>}
            {merge.undo.error && <p className="merge-error" role="alert">{merge.undo.error.message}</p>}
            <section className="workspace-grid">
              <ClipPlayerPanel
                key={selectedClip?.streamUrl ?? 'empty'}
                clip={selectedClip}
                tags={tags}
                activeUploaderProfile={workspace?.settings.activeUploaderProfile ?? ''}
                customUploaderProfiles={workspace?.settings.uploaderProfiles ?? []}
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
                isReverting={revertTrimMutation.isPending}
                onRevertTrim={(relativePath) => revertTrimMutation.mutateAsync(relativePath)}
                onUploaderTagChange={setExportUploaderTagId}
                onTrimModeChange={setTrimMode}
                mergeActive={merge.active}
                onToggleMerge={merge.toggle}
              />
              <RenderPanel
                workspace={workspace}
                progress={exportProgress}
                result={exportResult}
                isExporting={exportMutation.isPending}
                isCancelling={cancelExportMutation.isPending}
                busy={busy}
                ffmpegPrompt={ffmpegPrompt}
                onExport={(forceLocalExport) => void handleExport(forceLocalExport)}
                onCancel={() => cancelExportMutation.mutate()}
                onRefresh={handleRefresh}
                onInstallFfmpeg={() => void handleInstallFfmpegAndExport()}
                onDismissFfmpegPrompt={() => setFfmpegPrompt(null)}
              />
            </section>

            <ClipLibrary
              workspace={workspace}
              currentFolder={currentFolder}
              allFoldersToken={allFoldersToken}
              selectedClipPath={selectedClip?.relativePath ?? null}
              currentPage={displayPage}
              totalPages={totalPages}
              isLoading={workspaceQuery.isLoading}
              error={workspaceQuery.error instanceof Error ? workspaceQuery.error : null}
              onFolderOpen={handleFolderOpen}
              mergeActive={merge.active}
              mergeSelectedPaths={merge.active ? merge.selected.map(c => c.relativePath) : []}
              mergeTools={<ClipMergePanel merge={merge} busy={busy} />}
              mergeWorking={merge.working}
              onMergeSelect={merge.toggleClip}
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
