import { useCallback, useRef, useState, type RefObject } from 'react'
import { clamp } from '../lib/trim'
import type { ClipItemDto, TrimClipRequest, TrimClipResultDto } from '../api/contracts'

export function useVideoTrim(clip: ClipItemDto | null, videoRef: RefObject<HTMLVideoElement | null>, onTrim: (request: TrimClipRequest) => Promise<TrimClipResultDto>) {
  const [trimMode, setTrimMode] = useState(false)
  const [trimDuration, setTrimDuration] = useState(0)
  const [trimStart, setTrimStart] = useState(0)
  const [trimEnd, setTrimEnd] = useState(0)
  const [middleCutEnabled, setMiddleCutEnabled] = useState(false)
  const [middleCutStart, setMiddleCutStart] = useState(0)
  const [middleCutEnd, setMiddleCutEnd] = useState(0)
  const [trimPreviewing, setTrimPreviewing] = useState(false)
  const [playbackSeconds, setPlaybackSeconds] = useState(0)
  const [confirmation, setConfirmation] = useState<TrimClipRequest | null>(null)
  const [error, setError] = useState<string | null>(null)
  const saving = useRef(false)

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
    setConfirmation(null)
    setError(null)
    setTrimMode(true)
  }

  function seekVideo(value: number) {
    const next = clamp(value, 0, trimDuration)
    if (videoRef.current) videoRef.current.currentTime = next
    setPlaybackSeconds(next)
  }

  // "Itt legyen a kezdés / a vége": a videó pillanatnyi helyét veszi át. A lejátszóból
  // olvassuk ki, mert a playbackSeconds csak másodpercenként néhányszor frissül.
  const markStart = useCallback(() => {
    const now = videoRef.current?.currentTime
    if (now === undefined) return
    setPlaybackSeconds(now)
    setTrimStart(clamp(now, 0, Math.max(0, trimEnd - 0.2)))
  }, [videoRef, trimEnd])

  const markEnd = useCallback(() => {
    const now = videoRef.current?.currentTime
    if (now === undefined) return
    setPlaybackSeconds(now)
    setTrimEnd(clamp(now, Math.min(trimDuration, trimStart + 0.2), trimDuration))
  }, [videoRef, trimStart, trimDuration])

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
    videoRef.current?.pause()
    setTrimPreviewing(false)
    setError(null)
    setConfirmation({
      relativePath: clip.relativePath,
      keepStartSeconds: trimStart,
      keepEndSeconds: trimEnd,
      removeMiddleStartSeconds: middleCutEnabled ? middleCutStart : null,
      removeMiddleEndSeconds: middleCutEnabled ? middleCutEnd : null,
    })
  }

  async function confirmSaveTrim() {
    if (!confirmation || saving.current) return
    saving.current = true
    try {
      await onTrim(confirmation)
      setConfirmation(null)
      setTrimMode(false)
    } catch (error) {
      setConfirmation(null)
      setError(error instanceof Error ? error.message : 'Nem sikerült megvágni a videót.')
    } finally {
      saving.current = false
    }
  }

  return { trimMode, trimDuration, trimStart, trimEnd, middleCutEnabled, middleCutStart, middleCutEnd,
    trimPreviewing, playbackSeconds, trimOutputDuration, trimIsValid, timelinePercent,
    setTrimStart, setTrimEnd, setMiddleCutStart, setMiddleCutEnd, setTrimMode, setTrimPreviewing,
    handleVideoMetadataLoaded, handleVideoTimeUpdate, handleStartTrim, seekVideo, toggleMiddleCut,
    handlePreviewTrim, handleSaveTrim, markStart, markEnd,
    confirmation, setConfirmation, confirmSaveTrim, error,
  }
}
