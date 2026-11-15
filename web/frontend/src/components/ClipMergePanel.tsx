import type { ClipMergeState } from '../hooks/useClipMerge'
import { formatSeconds } from '../lib/trim'

export function ClipMergePanel({ merge, busy }: { merge: ClipMergeState; busy: boolean }) {
  if (!merge.active) return null
  const plan = merge.previewCurrent ? merge.preview.data : undefined
  const span = plan ? Math.max(...plan.parts.map(p => p.timelineStartSeconds + p.durationSeconds)) : 1
  return (
    <section className="merge-panel" aria-label="Klip összevonás">
      <div className="merge-heading">
        <div><p className="eyebrow">Klip összevonás</p><h3>{merge.selected.length} klip kijelölve</h3>
          <p className="muted">Ctrl + bal kattintással jelölj ki legalább két klipet. Ugyanígy törölheted a kijelölést.</p></div>
        <button className="ghost-button" onClick={merge.toggle} disabled={merge.working}>Mégse</button>
      </div>
      {merge.selected.length > 0 && <div className="merge-selected-list">
        {merge.selected.map(clip => <button key={clip.relativePath} className="folder-chip active" disabled={merge.working}
          title={`Kijelölés törlése: ${clip.displayName}`} onClick={() => merge.toggleClip(clip)}>{clip.displayName} <span aria-hidden="true">×</span></button>)}
      </div>}
      {merge.selected.length >= 2 && (!merge.previewCurrent || merge.preview.isFetching) &&
        <p role="status" className="muted">Időrend és átfedések ellenőrzése…</p>}
      {plan && <>
        <div className="merge-summary"><strong>{formatSeconds(plan.outputDurationSeconds)} összesen</strong>
          <span>{formatSeconds(plan.removedOverlapSeconds)} ismétlődés kihagyva</span>
          {plan.removedGapSeconds > 0.1 && <span>{formatSeconds(plan.removedGapSeconds)} időbeli rés átugorva</span>}
        </div>
        <ol className="merge-timeline" aria-label="Klipek időrendje">
          {plan.parts.map((part, i) => <li key={part.relativePath}>
            <div className="merge-part-heading"><span>{i + 1}. {merge.selected.find(c => c.relativePath === part.relativePath)?.displayName ?? part.fileName}</span>
              <small>{part.keepSeconds < 0.01 ? 'Teljesen benne van a többi klipben' : `${formatSeconds(part.keepSeconds)} megtartva`}</small></div>
            <div className="merge-track"><span className="merge-interval" style={{ left: `${part.timelineStartSeconds / span * 100}%`, width: `${part.durationSeconds / span * 100}%` }}>
              <span className="merge-overlap" style={{ width: `${part.skipSeconds / part.durationSeconds * 100}%` }} />
              <span className="merge-overlap merge-overlap-tail" style={{ width: `${Math.max(0, part.durationSeconds - part.skipSeconds - part.keepSeconds) / part.durationSeconds * 100}%` }} />
            </span></div>
          </li>)}
        </ol>
        <div className="merge-actions">
          <label className="field"><span>Az összevont klip neve (opcionális)</span><input value={merge.customName} disabled={merge.working}
            maxLength={180} onChange={e => merge.setCustomName(e.target.value)} placeholder="Az első klip neve marad meg" /></label>
          <button className="primary-button" disabled={busy || merge.preview.isFetching || !merge.previewCurrent}
            onClick={merge.submit}>{merge.merge.isPending ? 'Egyesítés és ellenőrzés…' : 'Klipek egyesítése'}</button>
        </div>
        <p className="merge-note">A kész videó ellenőrzése után az eredetik a lomtárba kerülnek. Az összevonás a program bezárásáig visszavonható.</p>
      </>}
      {merge.error && <p className="merge-error" role="alert">{merge.error}</p>}
    </section>
  )
}
