import { useEffect, useRef, useState, type MouseEvent } from 'react'
import type {
  ClipItemDto,
  SaveAnnotationRequest,
  TagDto,
  TrimClipRequest,
  TrimClipResultDto,
} from '../api/contracts'
import { ClipTrimEditor } from './ClipTrimEditor'
import { useVideoTrim } from '../hooks/useVideoTrim'
import { formatBytes, formatDateTime } from '../lib/formatters'

const uploaderNames = ['Balázs', 'Dávid', 'Bence', 'Máté', 'Gergő', 'Tamás', 'Péter', 'László', 'Zoltán', 'András', 'Gábor', 'Attila', 'József', 'János', 'Csaba', 'István', 'Sándor', 'Zsolt', 'Bálint', 'Márk', 'Kristóf', 'Norbert', 'Levente', 'Ádám', 'Roland', 'Richárd', 'Patrik', 'Krisztián', 'Milán', 'Kornél', 'Dániel']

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
  const learnedSubject = tags.find((tag) =>
    tag.id === clip?.suggestedSubjectTagId && !isUploaderTagName(tag.name, activeUploaderProfile, customUploaderProfiles))
  if (learnedSubject) return learnedSubject.id
  const folder = clip?.directoryRelativePath.toLowerCase()
  return tags.find((tag) =>
    folder?.includes(tag.name.toLowerCase()) && !isUploaderTagName(tag.name, activeUploaderProfile, customUploaderProfiles))?.id ?? ''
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
  onUploaderTagChange,
  onTrimModeChange,
  mergeActive, onToggleMerge,
}: ClipPlayerPanelProps) {
  const videoRef = useRef<HTMLVideoElement | null>(null)
  const [pendingName, setPendingName] = useState(clip?.assignedName ?? '')
  const [lastAssignedName, setLastAssignedName] = useState(clip?.assignedName)
  const [editedUploaderTagId, setEditedUploaderTagId] = useState<number | ''>()
  const uploaderTagId = editedUploaderTagId ?? initialUploaderTag(clip, tags, activeUploaderProfile)
  const [editedSubjectTagId, setEditedSubjectTagId] = useState<number | ''>()
  const defaultSubjectTagId = initialSubjectTag(clip, tags, activeUploaderProfile, customUploaderProfiles)
  const subjectTagId = editedSubjectTagId ?? defaultSubjectTagId
  const trim = useVideoTrim(clip, videoRef, onTrim)
  const { trimMode, trimDuration, setTrimMode, setTrimPreviewing, handleStartTrim, handleVideoMetadataLoaded, handleVideoTimeUpdate } = trim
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
        <div><p className="eyebrow">Lejátszó</p><h2>{clip?.displayName ?? 'Válassz egy klipet'}</h2></div>
        {clip ? <div className="section-heading-actions"><button className="secondary-button" aria-pressed={mergeActive} onClick={onToggleMerge} disabled={busy || trimMode}>⇄ Klip összevonás</button><button className="secondary-button trim-open-button" onClick={handleStartTrim} disabled={busy || mergeActive || trimDuration <= 0}>✂ Vágás</button><div className="inline-badge">{clip.fileName}</div></div> : null}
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
            <ClipTrimEditor clip={clip} trim={trim} isTrimming={isTrimming} busy={busy} onCancel={() => {
              videoRef.current?.pause()
              setTrimPreviewing(false)
              setTrimMode(false)
            }} />
          ) : (
            <div className="player-footer-unified card" style={{ padding: '24px 24px 80px 24px', marginTop: '18px', display: 'flex', flexDirection: 'column', gap: '24px', overflow: 'visible' }}>
              <div className="preview-header" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start' }}>
                <div><h3 style={{ margin: 0, fontSize: '1.55rem' }}>{clip.displayName}</h3><p style={{ margin: '4px 0 0 0', color: 'var(--text-soft)' }}>{clip.fileName}</p></div>
                <div style={{ display: 'flex', gap: '16px', color: 'var(--text-soft)', fontSize: '0.9rem' }}><span>{formatDateTime(clip.modifiedAtUtc)}</span><span>{formatBytes(clip.sizeBytes)}</span><span>{clip.directoryRelativePath}</span></div>
              </div>
              <div className="controls-row" style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1.2fr', gap: '24px', alignItems: 'end' }}>
                <label className="field clip-editor-field"><span>Feltöltő</span><select value={uploaderTagId} onChange={(event) => setEditedUploaderTagId(Number(event.target.value) || '')}><option value="">Válassz feltöltőt...</option>{tags.filter((tag) => isUploaderTagName(tag.name, activeUploaderProfile, customUploaderProfiles)).map((tag) => <option key={tag.id} value={tag.id}>{tag.name}</option>)}</select></label>
                <label className="field clip-editor-field"><span>Tárgy</span><select value={subjectTagId} onChange={(event) => setEditedSubjectTagId(Number(event.target.value) || '')}><option value="">Válassz tárgyat...</option>{tags.filter((tag) => !isUploaderTagName(tag.name, activeUploaderProfile, customUploaderProfiles)).map((tag) => <option key={tag.id} value={tag.id}>{tag.name}</option>)}</select></label>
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
