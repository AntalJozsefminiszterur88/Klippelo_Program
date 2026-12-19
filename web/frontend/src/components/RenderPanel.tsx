import type { ExportOperationDto, ExportProgressDto, WorkspaceStateDto } from '../api/contracts'

interface FfmpegPromptState {
  forceLocalExport: boolean
  installing: boolean
  error: string | null
}

interface RenderPanelProps {
  workspace?: WorkspaceStateDto
  progress?: ExportProgressDto
  result: ExportOperationDto | null
  isExporting: boolean
  isCancelling: boolean
  busy: boolean
  ffmpegPrompt?: FfmpegPromptState | null
  onExport: (forceLocalExport: boolean) => void
  onCancel: () => void
  onRefresh: () => void
  onInstallFfmpeg?: () => void
  onDismissFfmpegPrompt?: () => void
}

export function RenderPanel({
  workspace,
  progress,
  result,
  isExporting,
  isCancelling,
  busy,
  ffmpegPrompt,
  onExport,
  onCancel,
  onRefresh,
  onInstallFfmpeg,
  onDismissFfmpegPrompt,
}: RenderPanelProps) {
  const running = isExporting || progress?.isRunning === true
  const stopping = isCancelling || progress?.phase === 'cancelling'
  const canForceExport = !!workspace?.settings.exportRootPath && (workspace?.readyClipCount ?? 0) > 0 && !busy && !running

  return (
    <aside className="render-panel card">
      <div className="section-heading"><div><p className="eyebrow">Render</p><h2>Export vezérlés és állapot</h2></div></div>
      <div className="info-stack">
        <div className="info-card"><span>Aktuális mappa</span><strong>{workspace?.currentFolderLabel ?? 'OBS root'}</strong></div>
        <div className="info-card"><span>Klip a mappában</span><strong>{workspace?.clips.length ?? 0}</strong></div>
        <div className="info-card"><span>Render lista</span><strong>{workspace?.readyClipLabel ?? '0 klip készen áll renderelésre'}</strong></div>
        <div className="info-card"><span>Export cél</span><strong>{workspace?.settings.exportRootPath || (workspace?.settings.serverUrl ? 'Automatikus (ideiglenes mappa)' : 'Nincs beállítva')}</strong></div>
      </div>
      <div className="render-status-box">
        <span className="mini-label">Folyamatállapot</span>
        <p>{progress && progress.phase !== 'idle' ? progress.message : (workspace?.statusMessage ?? 'Betöltés...')}</p>
        <div className="render-progress-row">
          <div className={`render-progress-track ${progress?.isRunning ? 'active' : ''}`} role="progressbar" aria-label="Renderelés állapota" aria-valuemin={0} aria-valuemax={100} aria-valuenow={progress?.percent ?? 0}>
            <div className="render-progress-fill" style={{ width: `${progress?.percent ?? 0}%` }} />
          </div>
          <strong>{progress?.percent ?? 0}%</strong>
        </div>
        {progress?.isRunning && progress.total > 0 ? <span className="progress-detail">{progress.completed}/{progress.total} kész</span> : null}
      </div>
      <div className="render-actions render-actions-vertical">
        <button className="primary-button" onClick={() => running ? onCancel() : onExport(false)} disabled={running ? stopping || !progress?.isRunning : busy || !workspace?.canExportNamedClips || ffmpegPrompt?.installing === true}>{running ? (stopping ? 'Leállítás…' : 'Folyamat leállítása') : 'Renderelés indítása'}</button>
        <button className="secondary-button" onClick={() => onExport(true)} disabled={!canForceExport || ffmpegPrompt?.installing === true}>Kényszerített export</button>
        <button className="secondary-button" onClick={onRefresh} disabled={busy || ffmpegPrompt?.installing === true}>Könyvtár frissítése</button>
      </div>
      {ffmpegPrompt ? (
        <div className="render-ffmpeg-prompt" role="alert">
          <strong>Hiányzik az FFmpeg a rendereléshez</strong>
          <p>
            A klippek vágásához és feltöltéséhez FFmpeg szükséges, ami jelenleg nincs telepítve ezen a gépen. Egy gombnyomással telepítheted (újraindítás nélkül), majd a renderelés azonnal elindul.
          </p>
          {ffmpegPrompt.error ? <p className="render-ffmpeg-error">{ffmpegPrompt.error}</p> : null}
          <div className="render-ffmpeg-actions">
            <button
              type="button"
              className="primary-button"
              onClick={onInstallFfmpeg}
              disabled={ffmpegPrompt.installing}
            >
              {ffmpegPrompt.installing ? 'FFmpeg telepítése folyamatban…' : 'FFmpeg gyors telepítése'}
            </button>
            <button
              type="button"
              className="secondary-button"
              onClick={onDismissFfmpegPrompt}
              disabled={ffmpegPrompt.installing}
            >
              Mégse
            </button>
          </div>
        </div>
      ) : null}
      {result ? (
        <div className="export-summary">
          <strong>{result.exportedCount} export, {result.uploadedCount} feltöltés, {result.alreadyUploadedCount} kihagyás, {result.failedCount} hiba</strong>
          <p>{result.finalExportRootPath}</p>
          {result.messages.length > 0 ? <ul className="message-list">{result.messages.map((message, index) => <li key={index}>{message}</li>)}</ul> : null}
        </div>
      ) : null}
    </aside>
  )
}
