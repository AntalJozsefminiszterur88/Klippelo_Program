import { useQuery } from '@tanstack/react-query'
import { fetchCaptureDevices } from '../api/client'
import type {
  BuiltInCaptureSettings,
  CaptureAudioDeviceInfo,
  CaptureStatusDto,
} from '../api/contracts'
import { HotkeyInput } from './HotkeyInput'

interface BuiltInCaptureSettingsFormProps {
  value: BuiltInCaptureSettings
  status: CaptureStatusDto | null
  isLinux: boolean
  onChange: (value: BuiltInCaptureSettings) => void
}

const fpsOptions = [30, 60, 120, 144]
const heightOptions = [
  { value: 0, label: 'Eredeti felbontás' },
  { value: 1440, label: '1440p-re kicsinyítve' },
  { value: 1080, label: '1080p-re kicsinyítve' },
  { value: 720, label: '720p-re kicsinyítve' },
]

function clampNumber(raw: string, min: number, max: number, fallback: number): number {
  const parsed = Number.parseInt(raw, 10)
  if (Number.isNaN(parsed)) {
    return fallback
  }

  return Math.min(max, Math.max(min, parsed))
}

function DeviceSelect({
  value,
  devices,
  defaultLabel,
  disabled,
  onChange,
}: {
  value: string
  devices: CaptureAudioDeviceInfo[]
  defaultLabel: string
  disabled?: boolean
  onChange: (value: string) => void
}) {
  const known = devices.some((device) => device.id === value)
  return (
    <select value={value} disabled={disabled} onChange={(event) => onChange(event.target.value)}>
      <option value="">{defaultLabel}</option>
      {devices.map((device) => (
        <option key={device.id} value={device.id}>
          {device.name}
          {device.isDefault ? ' (alapértelmezett)' : ''}
        </option>
      ))}
      {value && !known ? <option value={value}>{value} (most nem elérhető)</option> : null}
    </select>
  )
}

/** A "Beépített rögzítő" beállításblokk: kép, hang, klipek és gyorsbillentyűk. */
export function BuiltInCaptureSettingsForm({ value, status, isLinux, onChange }: BuiltInCaptureSettingsFormProps) {
  const devicesQuery = useQuery({
    queryKey: ['capture-devices'],
    queryFn: fetchCaptureDevices,
    retry: false,
    staleTime: 10_000,
  })

  const devices = devicesQuery.data
  const monitors = devices?.monitors ?? []
  const outputs = devices?.audioOutputs ?? []
  const inputs = devices?.audioInputs ?? []
  const monitorKnown = monitors.some((monitor) => monitor.id === value.monitor)

  function set<K extends keyof BuiltInCaptureSettings>(key: K, next: BuiltInCaptureSettings[K]) {
    onChange({ ...value, [key]: next })
  }

  return (
    <div className="capture-settings">
      <div className="settings-card-panel">
        <h3>Kép</h3>
        <div className="capture-field-grid">
          <label className="capture-field">
            <span>Képernyő</span>
            <select value={value.monitor} onChange={(event) => set('monitor', event.target.value)}>
              <option value="">Elsődleges képernyő</option>
              {monitors.map((monitor) => (
                <option key={monitor.id} value={monitor.id}>
                  {monitor.name || monitor.id} — {monitor.width}×{monitor.height}
                  {monitor.refresh ? ` @ ${monitor.refresh} Hz` : ''}
                  {monitor.primary ? ' (elsődleges)' : ''}
                </option>
              ))}
              {value.monitor && !monitorKnown ? (
                <option value={value.monitor}>{value.monitor} (most nem elérhető)</option>
              ) : null}
            </select>
          </label>

          <label className="capture-field">
            <span>Képkockasebesség</span>
            <select value={value.fps} onChange={(event) => set('fps', Number(event.target.value))}>
              {fpsOptions.map((fps) => (
                <option key={fps} value={fps}>{fps} FPS</option>
              ))}
              {!fpsOptions.includes(value.fps) ? <option value={value.fps}>{value.fps} FPS</option> : null}
            </select>
          </label>

          <label className="capture-field">
            <span>Kodek</span>
            <select value={value.codec} onChange={(event) => set('codec', event.target.value as BuiltInCaptureSettings['codec'])}>
              <option value="h264">H.264 (mindenhol lejátszható)</option>
              <option value="hevc">HEVC / H.265 (kisebb fájl)</option>
              <option value="av1">AV1 (új videókártyákon)</option>
            </select>
          </label>

          <label className="capture-field">
            <span>Bitráta (kbps)</span>
            <input
              type="number"
              min={1000}
              max={150000}
              step={500}
              value={value.bitrateKbps}
              onChange={(event) => set('bitrateKbps', clampNumber(event.target.value, 1, 150000, value.bitrateKbps))}
            />
          </label>

          <label className="capture-field">
            <span>Felbontás</span>
            <select value={value.maxHeight} onChange={(event) => set('maxHeight', Number(event.target.value))}>
              {heightOptions.map((option) => (
                <option key={option.value} value={option.value}>{option.label}</option>
              ))}
              {!heightOptions.some((option) => option.value === value.maxHeight) ? (
                <option value={value.maxHeight}>{value.maxHeight}p-re kicsinyítve</option>
              ) : null}
            </select>
          </label>

          {isLinux ? (
            <label className="capture-field">
              <span>Képrögzítési mód (Linux)</span>
              <select
                value={value.videoBackend}
                onChange={(event) => set('videoBackend', event.target.value as BuiltInCaptureSettings['videoBackend'])}
              >
                <option value="auto">Automatikus (KMS, ha lehet)</option>
                <option value="kms">KMS / DMA-BUF (gyors, jogosultság kell)</option>
                <option value="x11">X11 (lassabb, nincs jogosultság-igény)</option>
              </select>
            </label>
          ) : null}
        </div>

        <label className="checkbox-field">
          <input type="checkbox" checked={value.drawCursor} onChange={(event) => set('drawCursor', event.target.checked)} />
          <span>Az egérmutató is látsszon a felvételen</span>
        </label>

        <small className="field-hint">
          A H.264 a biztos választás: a böngészős előnézet és a feltöltés is ezt szereti. {(value.bitrateKbps / 1000).toFixed(1)} Mbps
          mellett egy {value.longClipSeconds} másodperces klip kb. {Math.round((value.bitrateKbps * value.longClipSeconds) / 8000)} MB.
        </small>
        {devicesQuery.isError ? (
          <small className="settings-feedback is-error">
            Az eszközlista nem tölthető be: {devicesQuery.error instanceof Error ? devicesQuery.error.message : 'ismeretlen hiba'}
          </small>
        ) : null}
      </div>

      <div className="settings-card-panel">
        <h3>Klipek és gyorsbillentyűk</h3>
        <div className="capture-field-grid">
          <label className="capture-field">
            <span>Rövid klip hossza (mp)</span>
            <input
              type="number"
              min={5}
              max={300}
              value={value.shortClipSeconds}
              onChange={(event) => set('shortClipSeconds', clampNumber(event.target.value, 1, 300, value.shortClipSeconds))}
            />
          </label>
          <div className="capture-field">
            <span>Rövid klip gyorsbillentyűje</span>
            <HotkeyInput value={value.shortClipHotkey} onChange={(next) => set('shortClipHotkey', next)} />
          </div>
          <label className="capture-field">
            <span>Hosszú klip hossza (mp)</span>
            <input
              type="number"
              min={5}
              max={300}
              value={value.longClipSeconds}
              onChange={(event) => set('longClipSeconds', clampNumber(event.target.value, 1, 300, value.longClipSeconds))}
            />
          </label>
          <div className="capture-field">
            <span>Hosszú klip gyorsbillentyűje</span>
            <HotkeyInput value={value.longClipHotkey} onChange={(next) => set('longClipHotkey', next)} />
          </div>
        </div>
        <small className="field-hint">
          A klip a legközelebbi kulcskockától indul, ezért legfeljebb egy másodperccel lehet hosszabb a beállítottnál.
          Wayland alatt a globális gyorsbillentyű nem mindig működik — ott az asztali környezet saját gyorsbillentyűjéhez
          ezt a parancsot érdemes kötni: <code>curl -X POST http://127.0.0.1:5188/api/capture/save?kind=short</code>
        </small>
        {status?.hotkeyWarning ? <small className="settings-feedback is-error">{status.hotkeyWarning}</small> : null}

        <label className="checkbox-field">
          <input type="checkbox" checked={value.saveSound} onChange={(event) => set('saveSound', event.target.checked)} />
          <span>Hangjelzés a klip mentésekor</span>
        </label>
        {value.saveSound ? (
          <div className="capture-field-grid">
            <label className="capture-field">
              <span>Hangjelzés hangereje: {value.saveSoundVolumePercent}%</span>
              <input
                type="range"
                min={0}
                max={100}
                value={value.saveSoundVolumePercent}
                onChange={(event) => set('saveSoundVolumePercent', Number(event.target.value))}
              />
            </label>
            {isLinux ? (
              <label className="capture-field">
                <span>Hangjelzés kimenete</span>
                <DeviceSelect
                  value={value.saveSoundDevice}
                  devices={outputs}
                  defaultLabel="Alapértelmezett kimenet"
                  onChange={(next) => set('saveSoundDevice', next)}
                />
              </label>
            ) : null}
          </div>
        ) : null}
        {value.saveSound ? (
          <small className="field-hint">
            {isLinux
              ? 'Ha a hangjelzés nem a rögzített kimeneten szól (pl. EasyEffects mellett a hangkártyán közvetlenül), nem kerül bele a következő klipbe.'
              : 'Windowson a hangjelzés a rendszerhanggal együtt rögzül, ezért belekerülhet a közvetlenül utána mentett klipbe.'}
          </small>
        ) : null}
      </div>

      <div className="settings-card-panel">
        <h3>Hang</h3>
        <label className="checkbox-field">
          <input
            type="checkbox"
            checked={value.captureSystemAudio}
            onChange={(event) => set('captureSystemAudio', event.target.checked)}
          />
          <span>Rendszerhang (játék, Discord, böngésző) rögzítése</span>
        </label>
        {value.captureSystemAudio ? (
          <div className="capture-field-grid">
            <label className="capture-field">
              <span>Kimeneti eszköz</span>
              <DeviceSelect
                value={value.systemAudioDevice}
                devices={outputs}
                defaultLabel="Alapértelmezett kimenet (követi a váltást)"
                onChange={(next) => set('systemAudioDevice', next)}
              />
            </label>
            <label className="capture-field">
              <span>Hangerő: {value.systemVolumePercent}%</span>
              <input
                type="range"
                min={0}
                max={200}
                step={5}
                value={value.systemVolumePercent}
                onChange={(event) => set('systemVolumePercent', Number(event.target.value))}
              />
            </label>
          </div>
        ) : null}

        <label className="checkbox-field">
          <input
            type="checkbox"
            checked={value.captureMicrophone}
            onChange={(event) => set('captureMicrophone', event.target.checked)}
          />
          <span>Mikrofon rögzítése</span>
        </label>
        {value.captureMicrophone ? (
          <div className="capture-field-grid">
            <label className="capture-field">
              <span>Mikrofon</span>
              <DeviceSelect
                value={value.microphoneDevice}
                devices={inputs}
                defaultLabel="Alapértelmezett bemenet (követi a váltást)"
                onChange={(next) => set('microphoneDevice', next)}
              />
            </label>
            <label className="capture-field">
              <span>Hangerő: {value.microphoneVolumePercent}%</span>
              <input
                type="range"
                min={0}
                max={200}
                step={5}
                value={value.microphoneVolumePercent}
                onChange={(event) => set('microphoneVolumePercent', Number(event.target.value))}
              />
            </label>
          </div>
        ) : null}

        <div className="capture-field-grid">
          <label className="capture-field">
            <span>Hang–kép eltolás (ms)</span>
            <input
              type="number"
              min={-500}
              max={500}
              step={10}
              value={value.audioOffsetMs}
              onChange={(event) => set('audioOffsetMs', clampNumber(event.target.value, -500, 500, value.audioOffsetMs))}
            />
          </label>
        </div>
        <small className="field-hint">
          A rendszerhang és a mikrofon egy közös sávba keveredik (az előnézet, a vágás és az összefűzés ezt várja).
          {isLinux ? ' EasyEffects mellett az „alapértelmezett” bemenet a már szűrt mikrofon.' : ''} Az eltolást csak akkor
          állítsd, ha a hang hallhatóan elcsúszik a képhez képest: pozitív érték késlelteti a hangot.
        </small>
      </div>

      <label className="checkbox-field">
        <input type="checkbox" checked={value.autoStart} onChange={(event) => set('autoStart', event.target.checked)} />
        <span>A rögzítés a program indulásakor magától elinduljon</span>
      </label>
    </div>
  )
}
