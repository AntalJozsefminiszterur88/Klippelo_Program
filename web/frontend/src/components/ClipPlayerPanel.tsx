import { useEffect, useRef, useState, type MouseEvent } from 'react'
import type {
  ClipItemDto,
  SaveAnnotationRequest,
  TagDto,
  TrimClipRequest,
  TrimClipResultDto,
} from '../api/contracts'
import { formatBytes, formatDateTime } from '../lib/formatters'

const uploaderNames = ['Balázs', 'Dávid', 'Bence', 'Máté', 'Gergő', 'Tamás', 'Péter', 'László', 'Zoltán', 'András', 'Gábor', 'Attila', 'József', 'János', 'Csaba', 'István', 'Sándor', 'Zsolt', 'Bálint', 'Márk', 'Kristóf', 'Norbert', 'Levente', 'Ádám', 'Roland', 'Richárd', 'Patrik', 'Krisztián', 'Milán', 'Kornél', 'Dániel']
const defaultUploaderName = 'Balázs'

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

function initialUploaderTag(clip: ClipItemDto | null, tags: TagDto[]): number | '' {
  return clip?.uploaderTagId ?? tags.find((tag) => tag.name === defaultUploaderName)?.id ?? ''
}

function initialSubjectTag(clip: ClipItemDto | null, tags: TagDto[]): number | '' {
  if (clip?.subjectTagId) return clip.subjectTagId
  const folder = clip?.directoryRelativePath.toLowerCase()
  return tags.find((tag) => folder?.includes(tag.name.toLowerCase()) && !uploaderNames.includes(tag.name))?.id ?? ''
}

interface ClipPlayerPanelProps {
  clip: ClipItemDto | null
  tags: TagDto[]
  busy: boolean
  hasPreviousClip: boolean
  hasNextClip: boolean
  autoplay: boolean
  isSavingName: boolean
  isClearingName: boolean
  isDeleting: boolean
  isTrimming: boolean
  onSelectAdjacent: (direction: -1 | 1) => void
  onSaveAnnotation: (request: SaveAnnotationRequest) => Promise<void>
  onClearAnnotation: (relativePath: string) => Promise<void>
  onDelete: (clip: ClipItemDto) => Promise<void>
  onTrim: (request: TrimClipRequest) => Promise<TrimClipResultDto>
  onUploaderTagChange: (tagId: number | '') => void
  onTrimModeChange: (active: boolean) => void
}

export function ClipPlayerPanel({
  clip,
  tags,
  busy,
  hasPreviousClip,
  hasNextClip,
  autoplay,
  isSavingName,
  isClearingName,
  isDeleting,
  isTrimming,
  onSelectAdjacent,
  onSaveAnnotation,
  onClearAnnotation,
  onDelete,
  onTrim,
  onUploaderTagChange,
  onTrimModeChange,
}: ClipPlayerPanelProps) {
  const videoRef = useRef<HTMLVideoElement | null>(null)
  const [pendingName, setPendingName] = useState(clip?.assignedName ?? '')
  const [lastAssignedName, setLastAssignedName] = useState(clip?.assignedName)
  const [uploaderTagId, setUploaderTagId] = useState<number | ''>(() => initialUploaderTag(clip, tags))
  const [subjectTagId, setSubjectTagId] = useState<number | ''>(() => initialSubjectTag(clip, tags))
  const [trimMode, setTrimMode] = useState(false)
  const [trimDuration, setTrimDuration] = useState(0)
  const [trimStart, setTrimStart] = useState(0)
  const [trimEnd, setTrimEnd] = useState(0)
  const [middleCutEnabled, setMiddleCutEnabled] = useState(false)
  const [middleCutStart, setMiddleCutStart] = useState(0)
  const [middleCutEnd, setMiddleCutEnd] = useState(0)
  const [trimPreviewing, setTrimPreviewing] = useState(false)
  const [playbackSeconds, setPlaybackSeconds] = useState(0)

  useEffect(() => onUploaderTagChange(uploaderTagId), [onUploaderTagChange, uploaderTagId])
  useEffect(() => onTrimModeChange(trimMode), [onTrimModeChange, trimMode])

  if (lastAssignedName !== clip?.assignedName) {
    setLastAssignedName(clip?.assignedName)
    setPendingName(clip?.assignedName ?? '')
  }

  const streamUrl = clip?.streamUrl
  useEffect(() => {
    if (!autoplay || !streamUrl) return
    const frameId = requestAnimationFrame(() => void videoRef.current?.play().catch(() => {}))
    return () => cancelAnimationFrame(frameId)
  }, [autoplay, streamUrl])

  function preventFocusScroll(event: MouseEvent<HTMLButtonElement>) {
    event.preventDefault()
  }

  function handleVideoMetadataLoaded() {
    const duration = videoRef.current?.duration ?? 0
    if (!Number.isFinite(duration) || duration <= 0) return
    setTrimDuration(duration)
    setTrimEnd((current) => current > 0 && current <= duration ? current : duration)
  }

  function handleVideoTimeUpdate() {
    const video = videoRef.current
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
    const video = videoRef.current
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
    const next = clamp(value, 0, trimDuration)
    if (videoRef.current) videoRef.current.currentTime = next
    setPlaybackSeconds(next)
  }

  function toggleMiddleCut(enabled: boolean) {
    setMiddleCutEnabled(enabled)
    if (!enabled) return
    const span = trimEnd - trimStart
    setMiddleCutStart(trimStart + span * 0.4)
    setMiddleCutEnd(trimStart + span * 0.6)
  }

  async function handlePreviewTrim() {
    const video = videoRef.current
    if (!video) return
    video.currentTime = trimStart
    setPlaybackSeconds(trimStart)
    setTrimPreviewing(true)
    try { await video.play() } catch { setTrimPreviewing(false) }
  }

  const middleCutIsValid = !middleCutEnabled || (
    middleCutStart > trimStart && middleCutEnd > middleCutStart &&
    middleCutEnd < trimEnd && middleCutEnd - middleCutStart >= 0.1
  )
  const trimOutputDuration = Math.max(0, trimEnd - trimStart - (middleCutEnabled ? middleCutEnd - middleCutStart : 0))
  const trimIsValid = trimDuration > 0 && trimStart >= 0 && trimEnd <= trimDuration + 0.01 &&
    trimEnd - trimStart >= 0.2 && trimOutputDuration >= 0.2 && middleCutIsValid
  const timelinePercent = (value: number) => trimDuration > 0 ? clamp((value / trimDuration) * 100, 0, 100) : 0

  async function handleSaveTrim() {
    if (!clip || !trimIsValid) return
    const confirmed = window.confirm(
      `Az eredeti videó helyére a megvágott változat kerül.\n\n` +
      `Eredeti hossz: ${formatSeconds(trimDuration)}\n` +
      `Új hossz: ${formatSeconds(trimOutputDuration)}\n\nFolytatod?`,
    )
    if (!confirmed) return
    videoRef.current?.pause()
    setTrimPreviewing(false)
    try {
      const result = await onTrim({
        relativePath: clip.relativePath,
        keepStartSeconds: trimStart,
        keepEndSeconds: trimEnd,
        removeMiddleStartSeconds: middleCutEnabled ? middleCutStart : null,
        removeMiddleEndSeconds: middleCutEnabled ? middleCutEnd : null,
      })
      setTrimMode(false)
      window.alert(`A vágás elkészült. Új hossz: ${formatSeconds(result.outputDurationSeconds)}`)
    } catch (error) {
      window.alert(error instanceof Error ? error.message : 'Nem sikerült megvágni a videót.')
    }
  }

  async function handleSaveName() {
    if (!clip || !pendingName.trim()) return
    await onSaveAnnotation({
      relativePath: clip.relativePath,
      customName: pendingName.trim(),
      uploaderTagId: uploaderTagId || null,
      subjectTagId: subjectTagId || null,
    })
  }

  return (
    <article className="player-panel card">
      <div className="section-heading">
        <div><p className="eyebrow">Lejátszó</p><h2>{clip?.displayName ?? 'Válassz egy klipet'}</h2></div>
        {clip ? <div className="section-heading-actions"><button className="secondary-button trim-open-button" onClick={handleStartTrim} disabled={busy || trimDuration <= 0}>✂ Vágás</button><div className="inline-badge">{clip.fileName}</div></div> : null}
      </div>

      {clip ? (
        <>
          <div className="player-stage">
            <button className="player-nav player-nav-left" onMouseDown={preventFocusScroll} onClick={() => onSelectAdjacent(-1)} disabled={!hasPreviousClip || trimMode} aria-label="Előző videó"><span>&#8249;</span></button>
            <div className="video-frame video-frame-large">
              <video ref={videoRef} src={clip.streamUrl} controls preload="metadata" onLoadedMetadata={handleVideoMetadataLoaded} onTimeUpdate={handleVideoTimeUpdate} onEnded={() => setTrimPreviewing(false)} />
            </div>
            <button className="player-nav player-nav-right" onMouseDown={preventFocusScroll} onClick={() => onSelectAdjacent(1)} disabled={!hasNextClip || trimMode} aria-label="Következő videó"><span>&#8250;</span></button>
          </div>

          {trimMode ? (
            <div className="trim-editor card">
              <div className="trim-editor-header">
                <div><p className="eyebrow">Vágó</p><h3>{clip.displayName}</h3><p className="muted">A piros részek törlődnek. Az eredeti csak a sikeres feldolgozás végén lesz lecserélve.</p></div>
                <div className="trim-duration-summary"><span>Eredeti: {formatSeconds(trimDuration)}</span><strong>Új hossz: {formatSeconds(trimOutputDuration)}</strong></div>
              </div>
              <div className="trim-timeline" aria-label="Vágási idővonal">
                <div className="trim-removed" style={{ left: 0, width: `${timelinePercent(trimStart)}%` }} />
                <div className="trim-kept" style={{ left: `${timelinePercent(trimStart)}%`, width: `${timelinePercent(trimEnd) - timelinePercent(trimStart)}%` }} />
                {middleCutEnabled ? <div className="trim-removed trim-removed-middle" style={{ left: `${timelinePercent(middleCutStart)}%`, width: `${timelinePercent(middleCutEnd) - timelinePercent(middleCutStart)}%` }} /> : null}
                <div className="trim-removed" style={{ left: `${timelinePercent(trimEnd)}%`, right: 0 }} />
                <div className="trim-playhead" style={{ left: `${timelinePercent(playbackSeconds)}%` }} />
              </div>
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
              <div className="trim-actions">
                <button className="secondary-button" onClick={() => void handlePreviewTrim()} disabled={!trimIsValid || isTrimming}>{trimPreviewing ? 'Előnézet fut…' : 'Vágás előnézete'}</button>
                <button className="ghost-button" onClick={() => { videoRef.current?.pause(); setTrimPreviewing(false); setTrimMode(false) }} disabled={isTrimming}>Mégse</button>
                <button className="primary-button" onClick={() => void handleSaveTrim()} disabled={!trimIsValid || isTrimming}>{isTrimming ? 'Videó feldolgozása…' : 'Vágás mentése az eredetire'}</button>
              </div>
            </div>
          ) : (
            <div className="player-footer-unified card" style={{ padding: '24px 24px 80px 24px', marginTop: '18px', display: 'flex', flexDirection: 'column', gap: '24px', overflow: 'visible' }}>
              <div className="preview-header" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start' }}>
                <div><h3 style={{ margin: 0, fontSize: '1.55rem' }}>{clip.displayName}</h3><p style={{ margin: '4px 0 0 0', color: 'var(--text-soft)' }}>{clip.fileName}</p></div>
                <div style={{ display: 'flex', gap: '16px', color: 'var(--text-soft)', fontSize: '0.9rem' }}><span>{formatDateTime(clip.modifiedAtUtc)}</span><span>{formatBytes(clip.sizeBytes)}</span><span>{clip.directoryRelativePath}</span></div>
              </div>
              <div className="controls-row" style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1.2fr', gap: '24px', alignItems: 'end' }}>
                <label className="field clip-editor-field"><span>Feltöltő</span><select value={uploaderTagId} onChange={(event) => setUploaderTagId(Number(event.target.value) || '')}><option value="">Válassz feltöltőt...</option>{tags.filter((tag) => uploaderNames.includes(tag.name)).map((tag) => <option key={tag.id} value={tag.id}>{tag.name}</option>)}</select></label>
                <label className="field clip-editor-field"><span>Tárgy</span><select value={subjectTagId} onChange={(event) => setSubjectTagId(Number(event.target.value) || '')}><option value="">Válassz tárgyat...</option>{tags.filter((tag) => !uploaderNames.includes(tag.name)).map((tag) => <option key={tag.id} value={tag.id}>{tag.name}</option>)}</select></label>
                <label className="field clip-editor-field"><span>Végleges név</span><div className="clip-name-row"><input value={pendingName} onChange={(event) => setPendingName(event.target.value)} placeholder="clutch-1v3-inferno" /><button className="primary-button" onClick={() => void handleSaveName()} disabled={!pendingName.trim() || isSavingName}>Mentés</button></div></label>
              </div>
              <div className="action-row" style={{ display: 'flex', justifyContent: 'flex-end', gap: '12px' }}>
                <button className="secondary-button" onClick={() => void onClearAnnotation(clip.relativePath)} disabled={!clip.assignedName || isClearingName}>Név törlése</button>
                <button className="ghost-button" onClick={() => void onDelete(clip)} disabled={isDeleting}>Törlés</button>
              </div>
            </div>
          )}
        </>
      ) : <div className="empty-state empty-state-large"><strong>Nincs kiválasztott klip</strong><p>Válassz videót az alsó könyvtárból, és itt azonnal elindulhat az előnézet.</p></div>}
    </article>
  )
}
