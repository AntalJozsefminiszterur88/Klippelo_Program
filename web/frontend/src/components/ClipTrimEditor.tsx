import { clamp, formatSeconds } from '../lib/trim'
import { clipTitle } from '../lib/games'
import type { ClipItemDto } from '../api/contracts'
import type { useVideoTrim } from '../hooks/useVideoTrim'

interface ClipTrimEditorProps {
  clip: ClipItemDto
  trim: ReturnType<typeof useVideoTrim>
  isTrimming: boolean
  busy: boolean
  onCancel: () => void
}

export function ClipTrimEditor({ clip, trim, isTrimming, busy, onCancel }: ClipTrimEditorProps) {
  const { trimDuration, trimStart, trimEnd, middleCutEnabled, middleCutStart, middleCutEnd,
    trimPreviewing, playbackSeconds, trimOutputDuration, trimIsValid, timelinePercent,
    setTrimStart, setTrimEnd, setMiddleCutStart, setMiddleCutEnd, seekVideo, toggleMiddleCut,
    handlePreviewTrim, handleSaveTrim, confirmation, setConfirmation, confirmSaveTrim, error,
  } = trim
  return (
    <div className="trim-editor card">
      <div className="trim-editor-header">
        <div><p className="eyebrow">Vágó</p><h3 className="clip-title-text">{clipTitle(clip)}</h3><p className="muted">A piros részek kimaradnak. Az eredeti felvétel 14 napig megmarad, a vágás addig visszavonható.</p></div>
        <div className="trim-duration-summary"><span>Eredeti: {formatSeconds(trimDuration)}</span><strong>Új hossz: {formatSeconds(trimOutputDuration)}</strong></div>
      </div>
      <div className="trim-timeline" aria-label="Vágási idővonal">
        <div className="trim-removed" style={{ left: 0, width: `${timelinePercent(trimStart)}%` }} />
        <div className="trim-kept" style={{ left: `${timelinePercent(trimStart)}%`, width: `${timelinePercent(trimEnd) - timelinePercent(trimStart)}%` }} />
        {middleCutEnabled ? <div className="trim-removed trim-removed-middle" style={{ left: `${timelinePercent(middleCutStart)}%`, width: `${timelinePercent(middleCutEnd) - timelinePercent(middleCutStart)}%` }} /> : null}
        <div className="trim-removed" style={{ left: `${timelinePercent(trimEnd)}%`, right: 0 }} />
        <div className="trim-playhead" style={{ left: `${timelinePercent(playbackSeconds)}%` }} />
      </div>
      <fieldset className="trim-fields" disabled={isTrimming || !!confirmation}>
        <div className="trim-grid">
          <section className="trim-control-card">
            <div className="trim-control-heading"><strong>Kezdés</strong><span>{formatSeconds(trimStart)}</span></div>
            <input type="range" min={0} max={Math.max(0, trimEnd - 0.2)} step={0.1} value={trimStart} onChange={(event) => { const value = Number(event.target.value); setTrimStart(value); seekVideo(value) }} />
            <button className="secondary-button" onClick={() => setTrimStart(clamp(playbackSeconds, 0, Math.max(0, trimEnd - 0.2)))}>Kezdés a lejátszó helyén ({formatSeconds(playbackSeconds)})</button>
          </section>
          <section className="trim-control-card">
            <div className="trim-control-heading"><strong>Befejezés</strong><span>{formatSeconds(trimEnd)}</span></div>
            <input type="range" min={Math.min(trimDuration, trimStart + 0.2)} max={trimDuration} step={0.1} value={trimEnd} onChange={(event) => { const value = Number(event.target.value); setTrimEnd(value); seekVideo(value) }} />
            <button className="secondary-button" onClick={() => setTrimEnd(clamp(playbackSeconds, Math.min(trimDuration, trimStart + 0.2), trimDuration))}>Vége a lejátszó helyén ({formatSeconds(playbackSeconds)})</button>
          </section>
        </div>
        <section className="trim-middle-card">
          <label className="trim-checkbox"><input type="checkbox" checked={middleCutEnabled} onChange={(event) => toggleMiddleCut(event.target.checked)} /><span>Középső rész kivágása is</span></label>
          {middleCutEnabled ? (
            <div className="trim-grid trim-middle-controls">
              <label><span>Kivágás eleje: {formatSeconds(middleCutStart)}</span><input type="range" min={trimStart + 0.1} max={Math.max(trimStart + 0.1, middleCutEnd - 0.1)} step={0.1} value={middleCutStart} onChange={(event) => { const value = Number(event.target.value); setMiddleCutStart(value); seekVideo(value) }} /><button className="secondary-button" onClick={() => setMiddleCutStart(clamp(playbackSeconds, trimStart + 0.1, middleCutEnd - 0.1))}>Eleje a lejátszó helyén</button></label>
              <label><span>Kivágás vége: {formatSeconds(middleCutEnd)}</span><input type="range" min={Math.min(trimEnd - 0.1, middleCutStart + 0.1)} max={trimEnd - 0.1} step={0.1} value={middleCutEnd} onChange={(event) => { const value = Number(event.target.value); setMiddleCutEnd(value); seekVideo(value) }} /><button className="secondary-button" onClick={() => setMiddleCutEnd(clamp(playbackSeconds, middleCutStart + 0.1, trimEnd - 0.1))}>Vége a lejátszó helyén</button></label>
            </div>
          ) : null}
        </section>
      </fieldset>
      {error ? <p className="trim-feedback error" role="alert">{error}</p> : null}
      {confirmation ? (
        <div className="trim-confirmation" role="group" aria-label="Vágás megerősítése">
          <strong>A klip helyére a megvágott változat kerül.</strong>
          <p>{formatSeconds(trimDuration)} → {formatSeconds(trimOutputDuration)}. Az eredeti 14 napig megmarad, a „Vágás visszavonása” gombbal visszaállítható.</p>
          <div className="trim-actions">
            <button className="secondary-button" onClick={() => setConfirmation(null)} disabled={isTrimming}>Vissza a szerkesztéshez</button>
            <button className="primary-button" onClick={() => void confirmSaveTrim()} disabled={busy}>{isTrimming ? 'Videó feldolgozása…' : 'Igen, vágás mentése'}</button>
          </div>
          {isTrimming ? <p role="status">A vágás folyamatban van. A kész videó automatikusan újratöltődik.</p> : null}
        </div>
      ) : (
        <div className="trim-actions">
          <button className="secondary-button" onClick={() => void handlePreviewTrim()} disabled={!trimIsValid || isTrimming}>{trimPreviewing ? 'Előnézet fut…' : 'Vágás előnézete'}</button>
          <button className="ghost-button" onClick={onCancel} disabled={isTrimming}>Mégse</button>
          <button className="primary-button" onClick={() => void handleSaveTrim()} disabled={!trimIsValid || busy}>{isTrimming ? 'Videó feldolgozása…' : 'Vágás mentése az eredetire'}</button>
        </div>
      )}
    </div>
  )
}
