import type { ExportOperationDto, ExportProgressDto, WorkspaceStateDto } from '../api/contracts'

interface RenderPanelProps {
  workspace?: WorkspaceStateDto
  progress?: ExportProgressDto
  result: ExportOperationDto | null
  isExporting: boolean
  isCancelling: boolean
  busy: boolean
  onExport: (forceLocalExport: boolean) => void
  onCancel: () => void
  onRefresh: () => void
}

export function RenderPanel({ workspace, progress, result, isExporting, isCancelling, busy, onExport, onCancel, onRefresh }: RenderPanelProps) {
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
        <button className="primary-button" onClick={() => running ? onCancel() : onExport(false)} disabled={running ? stopping || !progress?.isRunning : busy || !workspace?.canExportNamedClips}>{running ? (stopping ? 'Leállítás…' : 'Folyamat leállítása') : 'Renderelés indítása'}</button>
        <button className="secondary-button" onClick={() => onExport(true)} disabled={!canForceExport}>Kényszerített export</button>
        <button className="secondary-button" onClick={onRefresh} disabled={busy}>Könyvtár frissítése</button>
      </div>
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
