import { useState } from 'react'
import {
  grantCapturePermission,
  restartCapture,
  saveCaptureReplay,
  startCapture,
  startCaptureRecording,
  stopCapture,
  stopCaptureRecording,
} from '../api/client'
import type { CaptureActionResultDto, CaptureAudioSourceStatus, CaptureStatusDto } from '../api/contracts'

interface CaptureStatusBarProps {
  status: CaptureStatusDto | null
}

const stateLabels: Record<CaptureStatusDto['state'], string> = {
  disabled: 'Kikapcsolva',
  missing: 'Nincs telepítve',
  stopped: 'Leállítva',
  starting: 'Indul…',
  capturing: 'Rögzít',
  error: 'Hiba',
}

function formatDuration(totalSeconds: number): string {
  const seconds = Math.max(0, Math.floor(totalSeconds))
  const minutes = Math.floor(seconds / 60)
  return `${minutes}:${String(seconds % 60).padStart(2, '0')}`
}

function LevelMeter({ label, source }: { label: string; source: CaptureAudioSourceStatus }) {
  if (!source.enabled) {
    return null
  }

  // -60 dB .. 0 dB -> 0 .. 100 %
  const percent = source.connected ? Math.min(100, Math.max(0, ((source.levelDb + 60) / 60) * 100)) : 0
  const silent = source.connected && source.silentSeconds >= 30
  const title = !source.connected
    ? `${label}: nincs kapcsolat az eszközzel`
    : silent
      ? `${label}: ${Math.round(source.silentSeconds)} másodperce néma`
      : `${label}: ${source.levelDb.toFixed(0)} dB`

  return (
    <div className={`capture-meter${!source.connected ? ' is-disconnected' : silent ? ' is-silent' : ''}`} title={title}>
      <span>{label}</span>
      <div className="capture-meter-track" role="meter" aria-label={title} aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(percent)}>
        <div className="capture-meter-fill" style={{ width: `${percent}%` }} />
      </div>
    </div>
  )
}

/** A beépített rögzítő élő állapota és kézi vezérlése a fejléc alatt. */
export function CaptureStatusBar({ status }: CaptureStatusBarProps) {
  const [busyAction, setBusyAction] = useState<string | null>(null)
  const [feedback, setFeedback] = useState<{ ok: boolean; text: string } | null>(null)

  if (!status || !status.modeEnabled) {
    return null
  }

  async function run(name: string, action: () => Promise<CaptureActionResultDto>) {
    if (busyAction) return
    setBusyAction(name)
    setFeedback(null)
    try {
      const result = await action()
      setFeedback({ ok: result.ok, text: result.message })
      if (result.ok) {
        window.setTimeout(() => setFeedback((current) => (current?.ok ? null : current)), 4000)
      }
    } catch (error) {
      setFeedback({ ok: false, text: error instanceof Error ? error.message : 'A művelet nem sikerült.' })
    } finally {
      setBusyAction(null)
    }
  }

  const capturing = status.state === 'capturing'
  const running = capturing || status.state === 'starting'
  const lastSaved = status.lastSavedClip
    ? `Utolsó klip: ${status.lastSavedClip}${status.lastSavedSeconds ? ` (${status.lastSavedSeconds.toFixed(0)} mp)` : ''}`
    : null

  return (
    <section className={`capture-bar card is-${status.state}`} aria-label="Beépített rögzítő">
      <div className="capture-bar-main">
        <span className={`status-pill capture-pill ${capturing ? 'is-online' : status.state === 'error' || status.state === 'missing' ? 'is-error' : 'is-offline'}`}>
          <span className="capture-dot" aria-hidden="true" />
          {status.recording ? `Felvétel ${formatDuration(status.recordingSeconds)}` : stateLabels[status.state]}
        </span>

        {capturing ? (
          <div className="capture-stats">
            <span title="Rögzített képkockák másodpercenként">
              <strong>{status.fps.toFixed(0)}</strong> / {status.targetFps} FPS
            </span>
            <span title="Eldobott képkockák az indulás óta" className={status.framesDropped > 0 ? 'has-drops' : undefined}>
              {status.framesDropped} eldobott
            </span>
            <span title="Ennyi van most a visszajátszási pufferben">
              puffer {status.bufferSeconds.toFixed(0)} mp
            </span>
            <span title={`${status.videoBackend} • ${status.encoder}`}>
              {status.width}×{status.height} • {status.encoder}
            </span>
          </div>
        ) : null}

        {capturing ? (
          <div className="capture-meters">
            <LevelMeter label="Rendszer" source={status.systemAudio} />
            <LevelMeter label="Mikrofon" source={status.microphone} />
          </div>
        ) : null}

        <div className="capture-actions">
          {capturing ? (
            <>
              <button
                type="button"
                className="secondary-button"
                disabled={busyAction !== null}
                onClick={() => void run('save-short', () => saveCaptureReplay('short'))}
              >
                Mentés {status.shortClipSeconds} mp
              </button>
              <button
                type="button"
                className="secondary-button"
                disabled={busyAction !== null}
                onClick={() => void run('save-long', () => saveCaptureReplay('long'))}
              >
                Mentés {status.longClipSeconds} mp
              </button>
              <button
                type="button"
                className={`secondary-button${status.recording ? ' is-recording' : ''}`}
                disabled={busyAction !== null}
                onClick={() =>
                  void run('recording', status.recording ? stopCaptureRecording : startCaptureRecording)
                }
              >
                {status.recording ? '■ Felvétel leállítása' : '● Felvétel'}
              </button>
            </>
          ) : null}

          {status.state === 'missing' ? null : running ? (
            <button
              type="button"
              className="ghost-button"
              disabled={busyAction !== null}
              onClick={() => void run('stop', stopCapture)}
            >
              {busyAction === 'stop' ? 'Leállítás…' : 'Rögzítés leállítása'}
            </button>
          ) : (
            <button
              type="button"
              className="secondary-button"
              disabled={busyAction !== null}
              onClick={() => void run('start', status.state === 'error' ? restartCapture : startCapture)}
            >
              {busyAction === 'start' ? 'Indítás…' : status.state === 'error' ? 'Újrapróbálás' : 'Rögzítés indítása'}
            </button>
          )}
        </div>
      </div>

      {status.error ? <p className="capture-bar-note is-error" role="alert">{status.error}</p> : null}
      {status.state === 'missing' && !status.error ? (
        <p className="capture-bar-note is-error">
          A rögzítő motor (klipper-capture) nincs a program mellett. A kiadott csomag tartalmazza; forrásból a capture/README.md szerint fordítható.
        </p>
      ) : null}
      {status.needsScreenPermission ? (
        <div className="capture-bar-note">
          <span>
            A gyors képrögzítéshez (KMS) egyszeri rendszergazdai engedély kell; addig a lassabb X11 mód fut.
          </span>
          <button
            type="button"
            className="secondary-button"
            disabled={busyAction !== null}
            onClick={() => void run('grant', grantCapturePermission)}
          >
            {busyAction === 'grant' ? 'Engedélyre vár…' : 'Engedély megadása'}
          </button>
        </div>
      ) : null}
      {status.hotkeyWarning ? <p className="capture-bar-note is-error">{status.hotkeyWarning}</p> : null}
      {status.lastSaveError ? <p className="capture-bar-note is-error">Mentési hiba: {status.lastSaveError}</p> : null}
      {feedback ? (
        <p className={`capture-bar-note${feedback.ok ? '' : ' is-error'}`} role="status">{feedback.text}</p>
      ) : lastSaved ? (
        <p className="capture-bar-note">{lastSaved}</p>
      ) : null}
    </section>
  )
}
