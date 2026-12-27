import { useRef, type KeyboardEvent, type PointerEvent, type RefObject } from 'react'
import { clamp, formatSeconds } from '../lib/trim'
import type { useVideoTrim } from '../hooks/useVideoTrim'

type Handle = 'start' | 'end' | 'middleStart' | 'middleEnd'

interface TrimVideoControlsProps {
  trim: ReturnType<typeof useVideoTrim>
  videoRef: RefObject<HTMLVideoElement | null>
  playing: boolean
  isTrimming: boolean
  busy: boolean
  onCancel: () => void
}

const handleLabels: Record<Handle, string> = {
  start: 'Kezdés',
  end: 'Befejezés',
  middleStart: 'Kivágás eleje',
  middleEnd: 'Kivágás vége',
}

/**
 * Vágás közben ez váltja a böngésző saját lejátszósávját: a videó idővonala, rajta a
 * húzható zöld vágási vonalakkal (kezdés, vége, és középső vágásnál még kettő), alatta
 * a lejátszás és a mentés gombjai. Így a vágáshoz nem kell legörgetni.
 */
export function TrimVideoControls({ trim, videoRef, playing, isTrimming, busy, onCancel }: TrimVideoControlsProps) {
  const trackRef = useRef<HTMLDivElement | null>(null)
  const { trimDuration, trimStart, trimEnd, middleCutEnabled, middleCutStart, middleCutEnd,
    trimPreviewing, playbackSeconds, trimOutputDuration, trimIsValid, timelinePercent,
    setTrimStart, setTrimEnd, setMiddleCutStart, setMiddleCutEnd, seekVideo, toggleMiddleCut,
    handlePreviewTrim, handleSaveTrim, confirmation, setConfirmation, confirmSaveTrim, error,
  } = trim
  const locked = isTrimming || !!confirmation

  const values: Record<Handle, number> = { start: trimStart, end: trimEnd, middleStart: middleCutStart, middleEnd: middleCutEnd }

  /** A vonal nem léphet át a szomszédján: mindig marad köztük egy kis távolság. */
  function limits(handle: Handle): [number, number] {
    switch (handle) {
      case 'start': return [0, Math.max(0, middleCutEnabled ? middleCutStart - 0.1 : trimEnd - 0.2)]
      case 'end': return [Math.min(trimDuration, middleCutEnabled ? middleCutEnd + 0.1 : trimStart + 0.2), trimDuration]
      case 'middleStart': return [trimStart + 0.1, Math.max(trimStart + 0.1, middleCutEnd - 0.1)]
      case 'middleEnd': return [Math.min(trimEnd - 0.1, middleCutStart + 0.1), trimEnd - 0.1]
    }
  }

  function moveHandle(handle: Handle, seconds: number) {
    const [min, max] = limits(handle)
    const value = clamp(seconds, min, max)
    if (handle === 'start') setTrimStart(value)
    else if (handle === 'end') setTrimEnd(value)
    else if (handle === 'middleStart') setMiddleCutStart(value)
    else setMiddleCutEnd(value)
    // A videó a vonalat követi, hogy látsszon, pontosan hol lesz a vágás.
    seekVideo(value)
  }

  function secondsAt(clientX: number): number {
    const rect = trackRef.current?.getBoundingClientRect()
    if (!rect || rect.width <= 0) return 0
    return clamp((clientX - rect.left) / rect.width, 0, 1) * trimDuration
  }

  function startDrag(event: PointerEvent<HTMLElement>) {
    if (locked || event.button !== 0) return
    event.preventDefault()
    event.stopPropagation()
    event.currentTarget.setPointerCapture(event.pointerId)
  }

  function endDrag(event: PointerEvent<HTMLElement>) {
    if (event.currentTarget.hasPointerCapture(event.pointerId)) {
      event.currentTarget.releasePointerCapture(event.pointerId)
    }
  }

  function handleKey(handle: Handle, event: KeyboardEvent<HTMLElement>) {
    if (locked || (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight')) return
    event.preventDefault()
    const step = (event.shiftKey ? 1 : 0.1) * (event.key === 'ArrowLeft' ? -1 : 1)
    moveHandle(handle, values[handle] + step)
  }

  function togglePlay() {
    const video = videoRef.current
    if (!video) return
    if (video.paused) void video.play().catch(() => {})
    else video.pause()
  }

  const handles: Handle[] = middleCutEnabled ? ['start', 'middleStart', 'middleEnd', 'end'] : ['start', 'end']

  return (
    <div className="trim-bar" role="group" aria-label="Vágás a videó idővonalán">
      <div
        ref={trackRef}
        className="trim-track"
        onPointerDown={(event) => {
          if (event.button !== 0) return
          event.preventDefault()
          event.currentTarget.setPointerCapture(event.pointerId)
          seekVideo(secondsAt(event.clientX))
        }}
        onPointerMove={(event) => {
          if (event.currentTarget.hasPointerCapture(event.pointerId)) seekVideo(secondsAt(event.clientX))
        }}
        onPointerUp={endDrag}
        onPointerCancel={endDrag}
      >
        <div className="trim-track-line">
          <div className="trim-track-removed" style={{ left: 0, width: `${timelinePercent(trimStart)}%` }} />
          <div className="trim-track-kept" style={{ left: `${timelinePercent(trimStart)}%`, width: `${timelinePercent(trimEnd) - timelinePercent(trimStart)}%` }} />
          {middleCutEnabled ? <div className="trim-track-removed" style={{ left: `${timelinePercent(middleCutStart)}%`, width: `${timelinePercent(middleCutEnd) - timelinePercent(middleCutStart)}%` }} /> : null}
          <div className="trim-track-removed" style={{ left: `${timelinePercent(trimEnd)}%`, right: 0 }} />
        </div>
        <div className="trim-track-playhead" style={{ left: `${timelinePercent(playbackSeconds)}%` }} />
        {handles.map((handle) => (
          <div
            key={handle}
            className="trim-handle"
            role="slider"
            tabIndex={locked ? -1 : 0}
            aria-label={handleLabels[handle]}
            aria-valuemin={Number(limits(handle)[0].toFixed(1))}
            aria-valuemax={Number(limits(handle)[1].toFixed(1))}
            aria-valuenow={Number(values[handle].toFixed(1))}
            aria-valuetext={formatSeconds(values[handle])}
            aria-disabled={locked}
            title={`${handleLabels[handle]}: ${formatSeconds(values[handle])}`}
            style={{ left: `${timelinePercent(values[handle])}%` }}
            onPointerDown={startDrag}
            onPointerMove={(event) => {
              if (event.currentTarget.hasPointerCapture(event.pointerId)) moveHandle(handle, secondsAt(event.clientX))
            }}
            onPointerUp={endDrag}
            onPointerCancel={endDrag}
            onKeyDown={(event) => handleKey(handle, event)}
          />
        ))}
      </div>

      <div className="trim-bar-row">
        <button className="trim-bar-play" onClick={togglePlay} aria-label={playing ? 'Szünet' : 'Lejátszás'}>{playing ? '❚❚' : '▶'}</button>
        <span className="trim-bar-time">{formatSeconds(playbackSeconds)} / {formatSeconds(trimDuration)}</span>
        <span className="trim-bar-summary">
          {formatSeconds(trimStart)} – {formatSeconds(trimEnd)}
          <strong>új hossz: {formatSeconds(trimOutputDuration)}</strong>
        </span>
        <span className="trim-bar-spacer" />
        {confirmation ? (
          <>
            <span className="trim-bar-confirm" title="Az eredeti 14 napig megmarad, a vágás addig visszavonható.">Vágás mentése: {formatSeconds(trimDuration)} → {formatSeconds(trimOutputDuration)} (visszavonható)</span>
            <button className="trim-bar-button" onClick={() => setConfirmation(null)} disabled={isTrimming}>Vissza</button>
            <button className="trim-bar-button is-primary" onClick={() => void confirmSaveTrim()} disabled={busy}>{isTrimming ? 'Feldolgozás…' : 'Igen, mentés'}</button>
          </>
        ) : (
          <>
            <button className="trim-bar-button" aria-pressed={middleCutEnabled} onClick={() => toggleMiddleCut(!middleCutEnabled)} disabled={isTrimming}>Középső vágás</button>
            <button className="trim-bar-button" onClick={() => void handlePreviewTrim()} disabled={!trimIsValid || isTrimming}>{trimPreviewing ? 'Előnézet fut…' : 'Előnézet'}</button>
            <button className="trim-bar-button" onClick={onCancel} disabled={isTrimming}>Mégse</button>
            <button className="trim-bar-button is-primary" onClick={() => void handleSaveTrim()} disabled={!trimIsValid || busy}>Mentés</button>
          </>
        )}
      </div>
      {error ? <p className="trim-bar-error" role="alert">{error}</p> : null}
    </div>
  )
}
