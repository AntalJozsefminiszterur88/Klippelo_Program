import { useEffect, useRef, useState, type MouseEvent } from 'react'
import type {
  ClipItemDto,
  RevertTrimResultDto,
  SaveAnnotationRequest,
  TagDto,
  TrimClipRequest,
  TrimClipResultDto,
} from '../api/contracts'
import { ClipTrimEditor } from './ClipTrimEditor'
import { SearchableSelect } from './SearchableSelect'
import { useVideoTrim } from '../hooks/useVideoTrim'
import { formatBytes, formatDateTime } from '../lib/formatters'
import { TrimVideoControls } from './TrimVideoControls'
import { clipTitle, detectGameTag } from '../lib/games'
import { formatSeconds } from '../lib/trim'

const uploaderNames = ['Balázs', 'Dávid', 'Bence', 'Máté', 'Gergő', 'Tamás', 'Péter', 'László', 'Zoltán', 'András', 'Gábor', 'Attila', 'József', 'János', 'Csaba', 'István', 'Sándor', 'Zsolt', 'Bálint', 'Márk', 'Kristóf', 'Norbert', 'Levente', 'Ádám', 'Roland', 'Richárd', 'Patrik', 'Krisztián', 'Milán', 'Kornél', 'Dániel']

const volumeStorageKey = 'klipper.playerVolume'
// Amíg a felhasználó nem állított hangerőt, fél hangerőn indulunk, nem teljesen.
const defaultVolume = 0.5

function readSavedVolume(): { volume: number; muted: boolean } {
  try {
    const saved = JSON.parse(window.localStorage.getItem(volumeStorageKey) ?? 'null') as { volume?: unknown; muted?: unknown } | null
    if (saved && typeof saved.volume === 'number' && saved.volume >= 0 && saved.volume <= 1) {
      return { volume: saved.volume, muted: saved.muted === true }
    }
  } catch {
    // Sérült vagy nem elérhető tároló: marad az alapérték.
  }
  return { volume: defaultVolume, muted: false }
}

function saveVolume(volume: number, muted: boolean) {
  try {
    window.localStorage.setItem(volumeStorageKey, JSON.stringify({ volume, muted }))
  } catch {
    // Privát módban a tároló írása tiltott lehet; a hangerő ettől még működik.
  }
}

function isUploaderTagName(
  tagName: string,
  activeUploaderProfile: string,
  customUploaderProfiles: string[],
): boolean {
  const normalized = tagName.trim().toLowerCase()
  if (!normalized) return false
  if (activeUploaderProfile && normalized === activeUploaderProfile.trim().toLowerCase()) return true
  if (customUploaderProfiles.some((name) => name.trim().toLowerCase() === normalized)) return true
  return uploaderNames.some((name) => name.toLowerCase() === normalized)
}

function isUploaderTag(
  tag: TagDto,
  activeUploaderProfile: string,
  customUploaderProfiles: string[],
): boolean {
  if (tag.is_uploader === true) return true
  return isUploaderTagName(tag.name, activeUploaderProfile, customUploaderProfiles)
}

function initialUploaderTag(clip: ClipItemDto | null, tags: TagDto[], activeUploaderProfile: string): number | '' {
  if (clip?.uploaderTagId) return clip.uploaderTagId
  const targetName = activeUploaderProfile.trim().toLowerCase()
  if (!targetName) return ''
  return tags.find((tag) => tag.name.trim().toLowerCase() === targetName)?.id ?? ''
}

function initialSubjectTag(
  clip: ClipItemDto | null,
  tags: TagDto[],
  activeUploaderProfile: string,
  customUploaderProfiles: string[],
): number | '' {
  if (clip?.subjectTagId) return clip.subjectTagId
  if (!clip) return ''
  const subjectTags = tags.filter((tag) => !isUploaderTag(tag, activeUploaderProfile, customUploaderProfiles))
  // 1. amit a program a korábbi javításokból megtanult, 2. a játék felismerése a mappa
  // és a Medal fájlnév alapján, 3. a régi, egyszerű "a mappa neve tartalmazza" szabály.
  const learnedSubject = subjectTags.find((tag) => tag.id === clip.suggestedSubjectTagId)
  if (learnedSubject) return learnedSubject.id
  const detected = detectGameTag(clip, subjectTags)
  if (detected) return detected.id
  const folder = clip.directoryRelativePath.toLowerCase()
  return subjectTags.find((tag) => folder.includes(tag.name.toLowerCase()))?.id ?? ''
}

interface ClipPlayerPanelProps {
  clip: ClipItemDto | null
  tags: TagDto[]
  activeUploaderProfile: string
  customUploaderProfiles: string[]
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
  isReverting: boolean
  onRevertTrim: (relativePath: string) => Promise<RevertTrimResultDto>
  onUploaderTagChange: (tagId: number | '') => void
  onTrimModeChange: (active: boolean) => void
  mergeActive: boolean
  onToggleMerge: () => void
}

export function ClipPlayerPanel({
  clip,
  tags,
  activeUploaderProfile,
  customUploaderProfiles,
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
  isReverting,
  onRevertTrim,
  onUploaderTagChange,
  onTrimModeChange,
  mergeActive, onToggleMerge,
}: ClipPlayerPanelProps) {
  const videoRef = useRef<HTMLVideoElement | null>(null)
  const [playing, setPlaying] = useState(false)
  const [pendingName, setPendingName] = useState(clip?.assignedName ?? '')
  const [lastAssignedName, setLastAssignedName] = useState(clip?.assignedName)
  const [editedUploaderTagId, setEditedUploaderTagId] = useState<number | ''>()
  const uploaderTagId = editedUploaderTagId ?? initialUploaderTag(clip, tags, activeUploaderProfile)
  const [editedSubjectTagId, setEditedSubjectTagId] = useState<number | ''>()
  const defaultSubjectTagId = initialSubjectTag(clip, tags, activeUploaderProfile, customUploaderProfiles)
  const subjectTagId = editedSubjectTagId ?? defaultSubjectTagId
  const uploaderOptions = tags
    .filter((tag) => isUploaderTag(tag, activeUploaderProfile, customUploaderProfiles))
    .map((tag) => ({ id: tag.id, label: tag.name }))
  const subjectOptions = tags
    .filter((tag) => !isUploaderTag(tag, activeUploaderProfile, customUploaderProfiles))
    .map((tag) => ({ id: tag.id, label: tag.name }))
  const title = clip ? clipTitle(clip) : 'Válassz egy klipet'
  const originalSeconds = clip?.trimOriginalDurationSeconds
  const [revertConfirming, setRevertConfirming] = useState(false)
  const [revertError, setRevertError] = useState<string | null>(null)

  // Windows alatt a lejátszó nyitva tartja a klip fájlját, amíg a videó be van töltve,
  // így a szerver nem tudná lecserélni. A csere idejére ezért elengedjük a videót; ha
  // a művelet nem sikerül (vagy a klip címe nem változik), visszatöltjük.
  async function withReleasedVideo<T>(action: () => Promise<T>): Promise<T> {
    const video = videoRef.current
    const source = video?.getAttribute('src')
    if (video && source) {
      video.pause()
      video.removeAttribute('src')
      video.load()
    }
    try {
      return await action()
    } finally {
      if (video && source && video.isConnected && !video.getAttribute('src')) {
        video.setAttribute('src', source)
        video.load()
      }
    }
  }

  const trim = useVideoTrim(clip, videoRef, (request) => withReleasedVideo(() => onTrim(request)))
  const { trimMode, trimDuration, setTrimMode, setTrimPreviewing, handleStartTrim, handleVideoMetadataLoaded, handleVideoTimeUpdate } = trim
  useEffect(() => onUploaderTagChange(uploaderTagId), [onUploaderTagChange, uploaderTagId])
  useEffect(() => onTrimModeChange(trimMode), [onTrimModeChange, trimMode])

  // Vágás közben az I a kezdést, az O a végét teszi a videó mostani helyére.
  const { markStart, markEnd } = trim
  const trimMarksLocked = isTrimming || !!trim.confirmation
  useEffect(() => {
    if (!trimMode || trimMarksLocked) return
    function handleKeyDown(event: KeyboardEvent) {
      if (event.defaultPrevented || event.repeat || event.altKey || event.ctrlKey || event.metaKey) return
      const target = event.target
      if (target instanceof HTMLElement) {
        const isSlider = target instanceof HTMLInputElement && (target.type === 'range' || target.type === 'checkbox')
        if (!isSlider && (target.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName))) return
      }
      const key = event.key.toLowerCase()
      if (key === 'i') {
        event.preventDefault()
        markStart()
      } else if (key === 'o') {
        event.preventDefault()
        markEnd()
      }
    }
    window.addEventListener('keydown', handleKeyDown)
    return () => window.removeEventListener('keydown', handleKeyDown)
  }, [trimMode, trimMarksLocked, markStart, markEnd])

  if (lastAssignedName !== clip?.assignedName) {
    setLastAssignedName(clip?.assignedName)
    setPendingName(clip?.assignedName ?? '')
  }

  const streamUrl = clip?.streamUrl
  // Minden klip új <video> elemet kap, ami magától teljes hangerőn indulna: a legutóbb
  // beállított hangerőt (és a némítást) visszaállítjuk, mielőtt bármi megszólalna.
  useEffect(() => {
    const video = videoRef.current
    if (!video || !streamUrl) return
    const saved = readSavedVolume()
    video.volume = saved.volume
    video.muted = saved.muted
  }, [streamUrl])

  useEffect(() => {
    if (!autoplay || !streamUrl) return
    const frameId = requestAnimationFrame(() => void videoRef.current?.play().catch(() => {}))
    return () => cancelAnimationFrame(frameId)
  }, [autoplay, streamUrl])

  function preventFocusScroll(event: MouseEvent<HTMLButtonElement>) {
    event.preventDefault()
  }

  function togglePlayback() {
    const video = videoRef.current
    if (!video) return
    if (video.paused) void video.play().catch(() => {})
    else video.pause()
  }

  function cancelTrim() {
    videoRef.current?.pause()
    setTrimPreviewing(false)
    setTrimMode(false)
  }

  async function handleRevertTrim() {
    if (!clip) return
    setRevertError(null)
    try {
      // Siker után a klip új címet kap, a panel újratöltődik, a megerősítés eltűnik.
      await withReleasedVideo(() => onRevertTrim(clip.relativePath))
    } catch (error) {
      setRevertError(error instanceof Error ? error.message : 'A vágás visszavonása nem sikerült.')
    }
  }

  async function handleSaveName() {
    if (!clip || !pendingName.trim()) return
    await onSaveAnnotation({
      relativePath: clip.relativePath,
      customName: pendingName.trim(),
      uploaderTagId: uploaderTagId || null,
      subjectTagId: subjectTagId || null,
      learnSubject: editedSubjectTagId !== undefined && editedSubjectTagId !== defaultSubjectTagId,
    })
    setEditedSubjectTagId(undefined)
  }

  return (
    <article className="player-panel card">
      <div className="section-heading">
        <div><p className="eyebrow">Lejátszó</p><h2 className="clip-title-text">{title}</h2></div>
        {clip ? <div className="section-heading-actions"><button className="secondary-button" aria-pressed={mergeActive} onClick={onToggleMerge} disabled={busy || trimMode}>⇄ Klip összevonás</button><button className="secondary-button trim-open-button" onClick={handleStartTrim} disabled={busy || mergeActive || trimDuration <= 0}>✂ Vágás</button>{originalSeconds != null ? <button className="secondary-button" aria-pressed={revertConfirming} onClick={() => { setRevertError(null); setRevertConfirming(!revertConfirming) }} disabled={busy || mergeActive || trimMode} title={`A vágás előtti eredeti (${formatSeconds(originalSeconds)}) még megvan, visszaállítható.`}>↶ Vágás visszavonása</button> : null}<div className="inline-badge">{clip.fileName}</div></div> : null}
      </div>

      {clip && originalSeconds != null && revertConfirming && !trimMode ? (
        <div className="trim-revert-bar" role="group" aria-label="Vágás visszavonása">
          <div>
            <p>Visszaállítod a vágás előtti eredetit ({formatSeconds(originalSeconds)})?</p>
            <small>A mostani, vágott változat a kukába kerül. A név és a címkék megmaradnak.</small>
            {revertError ? <small className="trim-revert-error" role="alert">{revertError}</small> : null}
          </div>
          <div className="trim-revert-actions">
            <button className="secondary-button" onClick={() => setRevertConfirming(false)} disabled={isReverting}>Mégse</button>
            <button className="primary-button" onClick={() => void handleRevertTrim()} disabled={busy}>{isReverting ? 'Visszaállítás…' : 'Igen, visszaállítás'}</button>
          </div>
        </div>
      ) : null}

      {clip ? (
        <>
          <div className="player-stage">
            <button className="player-nav player-nav-left" onMouseDown={preventFocusScroll} onClick={() => onSelectAdjacent(-1)} disabled={!hasPreviousClip || trimMode} aria-label="Előző videó"><span>&#8249;</span></button>
            <div className="video-frame video-frame-large">
              {/* Vágás közben a böngésző saját sávja helyett a vágó idővonal látszik a videón. */}
              <video ref={videoRef} src={clip.streamUrl} controls={!trimMode} preload="metadata" onClick={trimMode ? togglePlayback : undefined} onPlay={() => setPlaying(true)} onPause={() => setPlaying(false)} onVolumeChange={(event) => saveVolume(event.currentTarget.volume, event.currentTarget.muted)} onLoadedMetadata={handleVideoMetadataLoaded} onTimeUpdate={handleVideoTimeUpdate} onEnded={() => setTrimPreviewing(false)} />
              {trimMode ? <TrimVideoControls trim={trim} videoRef={videoRef} playing={playing} isTrimming={isTrimming} busy={busy} onCancel={cancelTrim} /> : null}
            </div>
            <button className="player-nav player-nav-right" onMouseDown={preventFocusScroll} onClick={() => onSelectAdjacent(1)} disabled={!hasNextClip || trimMode} aria-label="Következő videó"><span>&#8250;</span></button>
          </div>

          {trimMode ? (
            <ClipTrimEditor clip={clip} trim={trim} isTrimming={isTrimming} busy={busy} onCancel={cancelTrim} />
          ) : (
            <div className="player-footer-unified card" style={{ padding: '24px 24px 80px 24px', marginTop: '18px', display: 'flex', flexDirection: 'column', gap: '24px', overflow: 'visible' }}>
              <div className="preview-header" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start' }}>
                <div style={{ minWidth: 0 }}><h3 className="clip-title-text" style={{ margin: 0, fontSize: '1.55rem' }}>{title}</h3><p className="clip-title-text" style={{ margin: '4px 0 0 0', color: 'var(--text-soft)' }}>{clip.fileName}</p></div>
                <div style={{ display: 'flex', gap: '16px', color: 'var(--text-soft)', fontSize: '0.9rem', flexShrink: 0, whiteSpace: 'nowrap' }}><span>{formatDateTime(clip.modifiedAtUtc)}</span><span>{formatBytes(clip.sizeBytes)}</span><span>{clip.directoryRelativePath}</span></div>
              </div>
              <div className="controls-row" style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1.2fr', gap: '24px', alignItems: 'end' }}>
                <div className="field clip-editor-field"><span>Feltöltő</span><SearchableSelect ariaLabel="Feltöltő" placeholder="Válassz feltöltőt..." clearLabel="Nincs feltöltő" value={uploaderTagId} options={uploaderOptions} onChange={setEditedUploaderTagId} /></div>
                <div className="field clip-editor-field"><span>Tárgy</span><SearchableSelect ariaLabel="Tárgy" placeholder="Válassz tárgyat..." clearLabel="Nincs tárgy" value={subjectTagId} options={subjectOptions} onChange={setEditedSubjectTagId} /></div>
                <label className="field clip-editor-field"><span>Végleges név</span><div className="clip-name-row"><input value={pendingName} onChange={(event) => setPendingName(event.target.value)} placeholder="clutch-1v3-inferno" /><button className="primary-button" onClick={() => void handleSaveName()} disabled={busy || !pendingName.trim() || isSavingName}>Mentés</button></div></label>
              </div>
              <div className="action-row" style={{ display: 'flex', justifyContent: 'flex-end', gap: '12px' }}>
                <button className="secondary-button" onClick={() => void onClearAnnotation(clip.relativePath)} disabled={busy || !clip.assignedName || isClearingName}>Név törlése</button>
                <button className="ghost-button" onClick={() => void onDelete(clip)} disabled={busy || isDeleting}>Kukába helyezés</button>
              </div>
            </div>
          )}
        </>
      ) : <div className="empty-state empty-state-large"><strong>Nincs kiválasztott klip</strong><p>Válassz videót az alsó könyvtárból, és itt azonnal elindulhat az előnézet.</p></div>}
    </article>
  )
}
