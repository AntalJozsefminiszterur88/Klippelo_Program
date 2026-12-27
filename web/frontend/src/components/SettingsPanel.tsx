import { useState, type FormEvent } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import {
  applyUpdate,
  checkForUpdate,
  checkObsHealth,
  fetchSystemHealth,
  createUploaderProfile,
  deleteUploaderProfile,
  fetchSystemInfo,
  fetchUploaderProfiles,
  installFfmpeg,
  pickFolder,
  recoverMic,
  restartObs,
  selectActiveUploaderProfile,
  shutdownApp,
} from '../api/client'
import {
  defaultBuiltInCaptureSettings,
  type CaptureStatusDto,
  type ClipSourceMode,
  type SettingsDto,
  type UpdateCheckDto,
  type WorkspaceStateDto,
} from '../api/contracts'
import { BuiltInCaptureSettingsForm } from './BuiltInCaptureSettingsForm'

interface SettingsPanelProps {
  settings: SettingsDto
  workspace?: WorkspaceStateDto
  captureStatus: CaptureStatusDto | null
  isSaving: boolean
  onChange: (settings: SettingsDto) => void
  onCancel: () => void
  onSave: () => void
}

type SettingsTab = 'general' | 'profile'

function formatPlatformLabel(platform?: string): string {
  switch (platform) {
    case 'windows':
      return 'Windows'
    case 'linux':
      return 'Linux'
    case 'macos':
      return 'macOS'
    default:
      return 'Ismeretlen rendszer'
  }
}

export function SettingsPanel({
  settings,
  workspace,
  captureStatus,
  isSaving,
  onChange,
  onCancel,
  onSave,
}: SettingsPanelProps) {
  const queryClient = useQueryClient()
  const [activeTab, setActiveTab] = useState<SettingsTab>('general')
  const [updateCheck, setUpdateCheck] = useState<UpdateCheckDto | null>(null)
  const [updateStatus, setUpdateStatus] = useState<string | null>(null)
  const [updateError, setUpdateError] = useState<string | null>(null)
  const [checkingUpdate, setCheckingUpdate] = useState(false)
  const [applyingUpdate, setApplyingUpdate] = useState(false)
  const [pickingField, setPickingField] = useState<string | null>(null)
  const [shuttingDown, setShuttingDown] = useState(false)
  const [showApiSecret, setShowApiSecret] = useState(false)
  const [installingFfmpeg, setInstallingFfmpeg] = useState(false)
  const [ffmpegStatusMessage, setFfmpegStatusMessage] = useState<string | null>(null)
  const [ffmpegError, setFfmpegError] = useState<string | null>(null)
  const [checkingObsHealth, setCheckingObsHealth] = useState(false)
  const [restartingObs, setRestartingObs] = useState(false)
  const [obsHealthMessage, setObsHealthMessage] = useState<string | null>(null)
  const [obsHealthError, setObsHealthError] = useState<string | null>(null)
  const [recoveringMic, setRecoveringMic] = useState(false)
  const [micGuardMessage, setMicGuardMessage] = useState<string | null>(null)
  const [micGuardError, setMicGuardError] = useState<string | null>(null)

  const [newProfileName, setNewProfileName] = useState('')
  const [profileBusy, setProfileBusy] = useState(false)
  const [profileFeedback, setProfileFeedback] = useState<{ text: string; warning?: string | null; isError?: boolean } | null>(null)

  const systemInfoQuery = useQuery({
    queryKey: ['system-info'],
    queryFn: fetchSystemInfo,
    refetchInterval: 3000,
  })

  const profilesQuery = useQuery({
    queryKey: ['uploader-profiles'],
    queryFn: fetchUploaderProfiles,
  })

  const systemInfo = systemInfoQuery.data
  const profileState = profilesQuery.data
  const isWindows = systemInfo?.platform === 'windows'
  const isLinux = systemInfo?.platform === 'linux'
  const mode: ClipSourceMode =
    settings.clipSourceMode === 'medal' ? 'medal' : settings.clipSourceMode === 'builtin' ? 'builtin' : 'obs'
  const builtInCapture = { ...defaultBuiltInCaptureSettings, ...(settings.builtInCapture ?? {}) }

  function update<K extends keyof SettingsDto>(key: K, value: SettingsDto[K]) {
    onChange({ ...settings, [key]: value })
  }

  function handleModeChange(nextMode: ClipSourceMode) {
    onChange({ ...settings, clipSourceMode: nextMode })
  }

  async function refreshProfileQueries(nextActive: string, nextProfiles: string[]) {
    onChange({
      ...settings,
      activeUploaderProfile: nextActive,
      uploaderProfiles: nextProfiles,
    })
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['uploader-profiles'] }),
      queryClient.invalidateQueries({ queryKey: ['workspace'] }),
      queryClient.invalidateQueries({ queryKey: ['tags'] }),
    ])
  }

  async function handleSelectProfile(name: string) {
    if (profileBusy) return
    setProfileBusy(true)
    setProfileFeedback(null)
    try {
      const updated = await selectActiveUploaderProfile(name)
      await refreshProfileQueries(
        updated.activeProfile,
        updated.profiles.filter((item) => item.isCustom).map((item) => item.name),
      )
      setProfileFeedback({
        text: updated.activeProfile
          ? `Aktív profil beállítva: ${updated.activeProfile}`
          : 'Az aktív profil törölve lett.',
        warning: updated.warning,
      })
    } catch (error) {
      setProfileFeedback({
        text: error instanceof Error ? error.message : 'Nem sikerült kiválasztani a profilt.',
        isError: true,
      })
    } finally {
      setProfileBusy(false)
    }
  }

  async function handleCreateProfile(event: FormEvent) {
    event.preventDefault()
    if (profileBusy || !newProfileName.trim()) return
    setProfileBusy(true)
    setProfileFeedback(null)
    try {
      const updated = await createUploaderProfile(newProfileName.trim(), true)
      setNewProfileName('')
      await refreshProfileQueries(
        updated.activeProfile,
        updated.profiles.filter((item) => item.isCustom).map((item) => item.name),
      )
      setProfileFeedback({
        text: `Új profil létrehozva és aktiválva: ${updated.activeProfile}`,
        warning: updated.warning,
      })
    } catch (error) {
      setProfileFeedback({
        text: error instanceof Error ? error.message : 'Nem sikerült létrehozni a profilt.',
        isError: true,
      })
    } finally {
      setProfileBusy(false)
    }
  }

  async function handleDeleteProfile(name: string) {
    if (profileBusy) return
    setProfileBusy(true)
    setProfileFeedback(null)
    try {
      const updated = await deleteUploaderProfile(name)
      await refreshProfileQueries(
        updated.activeProfile,
        updated.profiles.filter((item) => item.isCustom).map((item) => item.name),
      )
      setProfileFeedback({ text: `Profil eltávolítva: ${name}` })
    } catch (error) {
      setProfileFeedback({
        text: error instanceof Error ? error.message : 'Nem sikerült törölni a profilt.',
        isError: true,
      })
    } finally {
      setProfileBusy(false)
    }
  }

  async function handlePickFolder(field: 'obsOutputPath' | 'sourceRootPath' | 'medalSourceRootPath' | 'exportRootPath') {
    setPickingField(field)
    setUpdateError(null)
    try {
      const current = settings[field]
      const result = await pickFolder(current)
      if (result.path) {
        if (field === 'obsOutputPath' && !settings.sourceRootPath.trim()) {
          onChange({
            ...settings,
            obsOutputPath: result.path,
            sourceRootPath: result.path,
          })
        } else {
          update(field, result.path)
        }
      }
    } catch (error) {
      setUpdateError(error instanceof Error ? error.message : 'A mappaválasztó nem nyitható meg.')
    } finally {
      setPickingField(null)
    }
  }

  async function handleCheckUpdate() {
    setCheckingUpdate(true)
    setUpdateError(null)
    setUpdateStatus(null)
    try {
      const result = await checkForUpdate()
      setUpdateCheck(result)
      setUpdateStatus(result.summary)
    } catch (error) {
      setUpdateError(error instanceof Error ? error.message : 'Nem sikerült ellenőrizni a frissítéseket.')
    } finally {
      setCheckingUpdate(false)
    }
  }

  async function handleApplyUpdate() {
    setApplyingUpdate(true)
    setUpdateError(null)
    setUpdateStatus('Frissítés letöltése és telepítése folyamatban…')
    try {
      const before = await fetchSystemHealth()
      const result = await applyUpdate()
      setUpdateStatus(result.message)

      window.setTimeout(() => {
        const startedAt = Date.now()
        let sawDown = false
        const timer = window.setInterval(async () => {
          if (Date.now() - startedAt > 120000) {
            window.clearInterval(timer)
            setApplyingUpdate(false)
            setUpdateError('A szerver újraindítása túllépte az időkorlátot. Frissítsd az oldalt kézzel.')
            return
          }

          const health = await fetchSystemHealth()
          if (!health.ok) {
            sawDown = true
            return
          }

          const instanceChanged = Boolean(
            before.instanceId && health.instanceId && health.instanceId !== before.instanceId,
          )
          if (instanceChanged || sawDown) {
            window.clearInterval(timer)
            window.location.reload()
          }
        }, 1000)
      }, 1200)
    } catch (error) {
      setApplyingUpdate(false)
      setUpdateError(error instanceof Error ? error.message : 'A frissítés sikertelen volt.')
    }
  }

  async function handleShutdown() {
    setShuttingDown(true)
    try {
      await shutdownApp()
      setUpdateStatus('A háttérfolyamat leállt. Bezárhatod ezt a böngészőfület.')
    } catch (error) {
      setShuttingDown(false)
      setUpdateError(error instanceof Error ? error.message : 'Nem sikerült leállítani a programot.')
    }
  }

  async function handleInstallFfmpeg() {
    if (installingFfmpeg) return
    setInstallingFfmpeg(true)
    setFfmpegError(null)
    setFfmpegStatusMessage('FFmpeg letöltése és beállítása folyamatban…')
    try {
      await installFfmpeg()
      await queryClient.invalidateQueries({ queryKey: ['system-info'] })
      setFfmpegStatusMessage('FFmpeg sikeresen telepítve és használatra kész.')
    } catch (error) {
      setFfmpegStatusMessage(null)
      setFfmpegError(error instanceof Error ? error.message : 'Nem sikerült telepíteni az FFmpeg-et.')
    } finally {
      setInstallingFfmpeg(false)
    }
  }

  async function handleCheckObsHealth() {
    if (checkingObsHealth) return
    setCheckingObsHealth(true)
    setObsHealthError(null)
    setObsHealthMessage(null)
    try {
      const result = await checkObsHealth()
      await queryClient.invalidateQueries({ queryKey: ['system-info'] })
      if (!result.obsRunning) {
        setObsHealthError('Az OBS jelenleg nem fut.')
      } else if (result.issues.length === 0) {
        setObsHealthMessage('Rendben — mindkét hangforrás és a Replay Buffer aktív.')
      } else {
        setObsHealthError(result.issues.map((item) => item.summary).join(' • '))
      }
    } catch (error) {
      setObsHealthError(error instanceof Error ? error.message : 'Nem sikerült ellenőrizni az OBS hangállapotát.')
    } finally {
      setCheckingObsHealth(false)
    }
  }

  async function handleRestartObs() {
    if (restartingObs) return
    setRestartingObs(true)
    setObsHealthError(null)
    setObsHealthMessage('OBS újraindítása folyamatban…')
    try {
      const result = await restartObs()
      await queryClient.invalidateQueries({ queryKey: ['system-info'] })
      if (result.ok && result.health.issues.length === 0) {
        setObsHealthMessage(result.message)
      } else {
        setObsHealthMessage(null)
        setObsHealthError(result.message)
      }
    } catch (error) {
      setObsHealthMessage(null)
      setObsHealthError(error instanceof Error ? error.message : 'Nem sikerült újraindítani az OBS-t.')
    } finally {
      setRestartingObs(false)
    }
  }

  async function handleRecoverMic() {
    if (recoveringMic) return
    setRecoveringMic(true)
    setMicGuardError(null)
    setMicGuardMessage(null)
    try {
      const status = await recoverMic()
      await queryClient.invalidateQueries({ queryKey: ['system-info'] })
      setMicGuardMessage(status.lastMessage ?? 'Ellenőrzés kész.')
    } catch (error) {
      setMicGuardError(error instanceof Error ? error.message : 'Nem sikerült ellenőrizni a mikrofont.')
    } finally {
      setRecoveringMic(false)
    }
  }

  const obsPlaceholder = isWindows ? 'C:\\Users\\Nev\\Videos\\OBS\\Incoming' : '~/Videos/OBS/Incoming'
  const rootPlaceholder = isWindows
    ? (mode === 'medal' ? 'C:\\Medal\\Clips' : 'C:\\Users\\Nev\\Videos\\OBS')
    : (mode === 'medal' ? '~/Videos/Medal' : '~/Videos/OBS')
  const exportPlaceholder = isWindows ? 'C:\\Users\\Nev\\Videos\\KlipperExports' : '~/Videos/KlipperExports'

  return (
    <section className="settings-layout card">
      <div className="settings-hero">
        <div>
          <p className="eyebrow">Beállítások</p>
          <h2>{activeTab === 'profile' ? 'Feltöltő profil' : 'Klippelő mód, mappák és frissítés'}</h2>
          <p className="muted">
            {activeTab === 'profile'
              ? 'Válaszd ki vagy hozz létre egy feltöltő profilt ehhez a klienshez. Feltöltéskor ez a név kerül első tagként a klipekre.'
              : 'Válaszd ki, hogy OBS Studio vagy Medal.tv klipeket használsz, állítsd be a mappákat, és innen ellenőrizheted a GitHub frissítéseket is.'}
          </p>
        </div>
        <div className="settings-actions">
          <button className="secondary-button" onClick={onCancel} disabled={applyingUpdate}>
            {activeTab === 'profile' ? 'Vissza a nézőhöz' : 'Mégse'}
          </button>
          {activeTab === 'general' ? (
            <button className="primary-button" onClick={onSave} disabled={isSaving || applyingUpdate}>
              Mentés és vissza
            </button>
          ) : null}
        </div>
      </div>

      <div className="settings-tabs" role="tablist" aria-label="Beállítások menü">
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'general'}
          className={`settings-tab${activeTab === 'general' ? ' is-active' : ''}`}
          onClick={() => setActiveTab('general')}
        >
          Általános
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'profile'}
          className={`settings-tab${activeTab === 'profile' ? ' is-active' : ''}`}
          onClick={() => setActiveTab('profile')}
        >
          Profil{profileState?.activeProfile ? ` (${profileState.activeProfile})` : ''}
        </button>
      </div>

      {activeTab === 'profile' ? (
        <div className="settings-grid">
          <article className="settings-form">
            <div className="settings-card-panel">
              <h3>Aktív feltöltő profil</h3>
              <div className="info-card">
                <span>Kiválasztott profil</span>
                <strong>{profileState?.activeProfile || 'Nincs kiválasztva'}</strong>
              </div>
              <small className="field-hint">
                Ha a profil aktív, az új klipeknél alapértelmezettként ez lesz a feltöltő, és feltöltéskor mindig első tagként kerül fel a weboldalra.
              </small>
            </div>

            <div className="settings-card-panel">
              <h3>Elérhető profilok</h3>
              {profilesQuery.isLoading ? (
                <p className="settings-feedback">Profilok betöltése…</p>
              ) : profileState && profileState.profiles.length > 0 ? (
                <div className="profile-grid">
                  {profileState.profiles.map((profile) => (
                    <div key={profile.name} className={`profile-card${profile.isActive ? ' is-active' : ''}`}>
                      <button
                        type="button"
                        className="profile-card-select"
                        disabled={profileBusy}
                        onClick={() => void handleSelectProfile(profile.name)}
                      >
                        <strong>{profile.name}</strong>
                        <span className="profile-card-meta">
                          {profile.isOnServer
                            ? `Szerver címke #${profile.serverTagId}`
                            : 'Helyi profil'}
                          {profile.isActive ? ' • Aktív' : ''}
                        </span>
                      </button>
                      {profile.isCustom ? (
                        <button
                          type="button"
                          className="profile-delete-button"
                          disabled={profileBusy}
                          title="Helyi profil eltávolítása"
                          onClick={() => void handleDeleteProfile(profile.name)}
                        >
                          ✕
                        </button>
                      ) : null}
                    </div>
                  ))}
                </div>
              ) : (
                <p className="settings-feedback">Még nincs egyetlen profil sem. Hozz létre egyet alább!</p>
              )}
            </div>

            <form className="settings-card-panel" onSubmit={(event) => void handleCreateProfile(event)}>
              <h3>Új profil létrehozása</h3>
              <label className="field">
                <span>Feltöltő neve (első tag a weboldalon)</span>
                <div className="field-input-row">
                  <input
                    value={newProfileName}
                    onChange={(event) => setNewProfileName(event.target.value)}
                    placeholder="pl. Peti, Anna, Balázs"
                    maxLength={40}
                  />
                  <button
                    type="submit"
                    className="primary-button"
                    disabled={profileBusy || !newProfileName.trim()}
                  >
                    {profileBusy ? 'Mentés…' : 'Létrehozás és aktiválás'}
                  </button>
                </div>
              </label>
              {profileFeedback ? (
                <p className={`settings-feedback${profileFeedback.isError ? ' is-error' : ''}`}>
                  {profileFeedback.text}
                </p>
              ) : null}
              {profileFeedback?.warning ? (
                <p className="settings-feedback is-error">{profileFeedback.warning}</p>
              ) : null}
            </form>
          </article>

          <aside className="settings-summary">
            <div className="settings-card-panel">
              <h3>Hogyan működik a profil?</h3>
              <p className="settings-feedback">
                1. A kiválasztott profil automatikusan alapértelmezett feltöltő lesz a klipnézőben.
              </p>
              <p className="settings-feedback">
                2. Feltöltéskor a szervernek küldött címkelistában mindig a feltöltő profil tagje kerül az <strong>első helyre</strong>, utána pedig a játék/téma tag.
              </p>
              <p className="settings-feedback">
                3. Szerverkapcsolat: {profileState?.serverReachable ? 'Elérhető' : 'Nem elérhető / offline'}.
              </p>
            </div>
          </aside>
        </div>
      ) : (
        <div className="settings-grid">
          <article className="settings-form">
            <div className="field">
              <span>Klippelő mód</span>
              <div className="mode-switch" role="group" aria-label="Klippelő mód választó">
                <button
                  type="button"
                  className={`mode-option${mode === 'obs' ? ' is-active' : ''}`}
                  onClick={() => handleModeChange('obs')}
                >
                  <strong>OBS Studio</strong>
                  <small>Beépített automatikus játék/film/Discord szortírozó</small>
                </button>
                <button
                  type="button"
                  className={`mode-option${mode === 'medal' ? ' is-active' : ''}`}
                  onClick={() => handleModeChange('medal')}
                >
                  <strong>Medal.tv</strong>
                  <small>Medal klipmappa + opcionális clips.json címimport</small>
                </button>
                <button
                  type="button"
                  className={`mode-option${mode === 'builtin' ? ' is-active' : ''}`}
                  onClick={() => handleModeChange('builtin')}
                >
                  <strong>Beépített rögzítő</strong>
                  <small>A program maga rögzít, OBS nélkül — ugyanazzal a szortírozóval</small>
                </button>
              </div>
            </div>

            {mode === 'obs' ? (
              <>
                <label className="field">
                  <span>OBS kimeneti mappa (ahová az OBS ment)</span>
                  <div className="field-input-row">
                    <input
                      value={settings.obsOutputPath}
                      onChange={(event) => update('obsOutputPath', event.target.value)}
                      placeholder={obsPlaceholder}
                    />
                    <button
                      type="button"
                      className="secondary-button"
                      disabled={pickingField !== null}
                      onClick={() => void handlePickFolder('obsOutputPath')}
                    >
                      Tallózás
                    </button>
                  </div>
                  <small className="field-hint">
                    A beépített szortírozó ezt a mappát figyeli, és az aktív játék mappájába rendezi a klipeket.
                  </small>
                </label>

                <label className="field">
                  <span>Klipek gyökérmappa (opcionális — ha üres, az OBS kimeneti mappa)</span>
                  <div className="field-input-row">
                    <input
                      value={settings.sourceRootPath}
                      onChange={(event) => update('sourceRootPath', event.target.value)}
                      placeholder={rootPlaceholder}
                    />
                    <button
                      type="button"
                      className="secondary-button"
                      disabled={pickingField !== null}
                      onClick={() => void handlePickFolder('sourceRootPath')}
                    >
                      Tallózás
                    </button>
                  </div>
                </label>

                <label className="checkbox-field">
                  <input
                    type="checkbox"
                    checked={settings.keepRunningInBackgroundWhenObs}
                    onChange={(event) => update('keepRunningInBackgroundWhenObs', event.target.checked)}
                  />
                  <span>Fusson a háttérben és induljon el automatikusan gépinduláskor (OBS módban)</span>
                </label>
              </>
            ) : mode === 'builtin' ? (
              <>
                <label className="field">
                  <span>Klipek gyökérmappa (ide kerülnek a játékok mappái)</span>
                  <div className="field-input-row">
                    <input
                      value={settings.sourceRootPath}
                      onChange={(event) => update('sourceRootPath', event.target.value)}
                      placeholder={rootPlaceholder}
                    />
                    <button
                      type="button"
                      className="secondary-button"
                      disabled={pickingField !== null}
                      onClick={() => void handlePickFolder('sourceRootPath')}
                    >
                      Tallózás
                    </button>
                  </div>
                  <small className="field-hint">
                    A rögzítő ide ment, a szortírozó pedig az éppen futó játék mappájába rendezi a klipet — külön OBS kimeneti mappa nem kell.
                  </small>
                </label>

                <label className="checkbox-field">
                  <input
                    type="checkbox"
                    checked={settings.keepRunningInBackgroundWhenObs}
                    onChange={(event) => update('keepRunningInBackgroundWhenObs', event.target.checked)}
                  />
                  <span>Fusson a háttérben és induljon el automatikusan gépinduláskor (a rögzítéssel együtt)</span>
                </label>

                <BuiltInCaptureSettingsForm
                  value={builtInCapture}
                  status={captureStatus}
                  isLinux={isLinux}
                  onChange={(next) => update('builtInCapture', next)}
                />
              </>
            ) : (
              <>
                <label className="field">
                  <span>Medal klipek mappa</span>
                  <div className="field-input-row">
                    <input
                      value={settings.medalSourceRootPath}
                      onChange={(event) => update('medalSourceRootPath', event.target.value)}
                      placeholder={rootPlaceholder}
                    />
                    <button
                      type="button"
                      className="secondary-button"
                      disabled={pickingField !== null}
                      onClick={() => void handlePickFolder('medalSourceRootPath')}
                    >
                      Tallózás
                    </button>
                  </div>
                </label>

                <label className="field">
                  <span>Medal clips.json útvonal (opcionális)</span>
                  <input
                    value={settings.medalClipsJsonPath}
                    onChange={(event) => update('medalClipsJsonPath', event.target.value)}
                    placeholder={isWindows ? 'Üresen hagyva automatikus (%APPDATA%\\Medal\\store\\clips.json)' : '/path/to/clips.json'}
                  />
                  <small className="field-hint">
                    Ha megadod (vagy Windows-on alapértelmezett helyen van), a Medalban adott címek automatikusan megjelennek.
                  </small>
                </label>
              </>
            )}

            <label className="field">
              <span>Export mappa (opcionális)</span>
              <div className="field-input-row">
                <input
                  value={settings.exportRootPath}
                  onChange={(event) => update('exportRootPath', event.target.value)}
                  placeholder={exportPlaceholder}
                />
                <button
                  type="button"
                  className="secondary-button"
                  disabled={pickingField !== null}
                  onClick={() => void handlePickFolder('exportRootPath')}
                >
                  Tallózás
                </button>
              </div>
              <small className="field-hint">
                Online feltöltéshez nem kötelező — üresen hagyva automatikus ideiglenes mappát használ. Csak helyi (kényszerített) exporthoz kell.
              </small>
            </label>

            <label className="field">
              <span>Hash / Feltöltő API URL</span>
              <input
                value={settings.serverUrl}
                onChange={(event) => update('serverUrl', event.target.value)}
                placeholder="https://umkgl.duckdns.org"
              />
            </label>

            <div className="field">
              <span>Klipper API Secret</span>
              <div className="field-input-row">
                <input
                  type={showApiSecret ? 'text' : 'password'}
                  autoComplete="new-password"
                  value={settings.apiSecret ?? ''}
                  onChange={(event) =>
                    onChange({
                      ...settings,
                      apiSecret: event.target.value,
                      clearApiSecret: false,
                    })
                  }
                  placeholder={
                    settings.clearApiSecret
                      ? 'Mentéskor törlődik…'
                      : settings.hasApiSecret
                        ? `Beállítva (${settings.apiSecretPreview ?? '••••'}) — új megadásához írd be ide`
                        : 'Illeszd be a szervertől kapott KLIPPER_API_SECRET kulcsot'
                  }
                />
                <button
                  type="button"
                  className="secondary-button"
                  onClick={() => setShowApiSecret((current) => !current)}
                >
                  {showApiSecret ? 'Elrejt' : 'Mutat'}
                </button>
                {settings.hasApiSecret && !settings.clearApiSecret ? (
                  <button
                    type="button"
                    className="secondary-button"
                    onClick={() =>
                      onChange({
                        ...settings,
                        apiSecret: '',
                        clearApiSecret: true,
                      })
                    }
                  >
                    Törlés
                  </button>
                ) : null}
              </div>
              <small className="field-hint">
                {settings.clearApiSecret
                  ? 'A tárolt API secret törlésre van jelölve (a „Mentés és vissza” gombra lép életbe).'
                  : settings.hasApiSecret
                    ? `Állapot: Beállítva (${settings.apiSecretPreview ?? 'rejtett'}). Mentéskor a helyi .env fájlba kerül.`
                    : 'A feltöltéshez és duplikáció-ellenőrzéshez kötelező. Mentéskor a helyi .env fájlba kerül.'}
              </small>
            </div>
          </article>

          <aside className="settings-summary">
            <div className="settings-card-panel">
              <h3>{mode === 'obs' ? 'Rendszer és szortírozó' : mode === 'builtin' ? 'Rendszer, rögzítő és szortírozó' : 'Rendszer'}</h3>
              <div className="info-card">
                <span>Felismert rendszer</span>
                <strong>
                  {systemInfo
                    ? `${formatPlatformLabel(systemInfo.platform)} • v${systemInfo.version} (${systemInfo.installMode === 'git' ? 'Git repó' : 'Release'})`
                    : 'Betöltés…'}
                </strong>
              </div>
              {mode === 'builtin' ? (
                <div className="info-card">
                  <span>Beépített rögzítő</span>
                  <span className={`status-pill ${captureStatus?.state === 'capturing' ? 'is-online' : 'is-offline'}`}>
                    {!captureStatus || !captureStatus.modeEnabled
                      ? 'Mentés után indul'
                      : captureStatus.state === 'capturing'
                        ? `Rögzít (${captureStatus.fps.toFixed(0)} FPS)`
                        : captureStatus.state === 'starting'
                          ? 'Indul…'
                          : captureStatus.state === 'missing'
                            ? 'Nincs telepítve'
                            : captureStatus.state === 'error'
                              ? 'Hiba'
                              : 'Leállítva'}
                  </span>
                  {captureStatus?.state === 'capturing' ? (
                    <small className="settings-feedback">
                      {captureStatus.width}×{captureStatus.height} • {captureStatus.encoder} • {captureStatus.videoBackend}
                    </small>
                  ) : null}
                  {captureStatus?.engineVersion ? (
                    <small className="settings-feedback">Motor: klipper-capture {captureStatus.engineVersion}</small>
                  ) : null}
                  {captureStatus?.error ? (
                    <small className="settings-feedback is-error">{captureStatus.error}</small>
                  ) : null}
                </div>
              ) : null}
              {mode !== 'medal' ? (
                <>
                  <div className="info-card">
                    <span>{mode === 'obs' ? 'OBS szortírozó állapota' : 'Klipszortírozó állapota'}</span>
                    <span className={`status-pill ${systemInfo?.obsSorter.isRunning ? 'is-online' : 'is-offline'}`}>
                      {systemInfo?.obsSorter.isRunning
                        ? `Aktív (${systemInfo.obsSorter.loadedGamesCount} játék felismerő)`
                        : systemInfo?.obsSorter.isEnabled
                          ? 'Várakozik'
                          : 'Kikapcsolva'}
                    </span>
                    {systemInfo?.obsSorter.lastSortedClip ? (
                      <small className="settings-feedback">
                        Utolsó: {systemInfo.obsSorter.lastSortedClip} → {systemInfo.obsSorter.lastSortedFolder}
                      </small>
                    ) : null}
                    {systemInfo?.obsSorter.lastError ? (
                      <small className="settings-feedback is-error">{systemInfo.obsSorter.lastError}</small>
                    ) : null}
                  </div>
                  <div className="info-card">
                    <span>Automatikus indítás gépinduláskor</span>
                    <span className={`status-pill ${systemInfo?.autostartEnabled ? 'is-online' : 'is-offline'}`}>
                      {systemInfo?.autostartEnabled ? 'Aktív' : 'Kikapcsolva'}
                    </span>
                    {systemInfo?.autostartError ? (
                      <small className="settings-feedback is-error">{systemInfo.autostartError}</small>
                    ) : null}
                  </div>
                  {mode === 'obs' ? (
                  <div className="info-card">
                    <span>OBS hang- és Replay figyelő</span>
                    {(() => {
                      const health = systemInfo?.obsHealth
                      const healthy = Boolean(health?.obsRunning && health.issues.length === 0)
                      const pillLabel = !health
                        ? 'Ellenőrzés…'
                        : !health.obsRunning
                          ? 'OBS nem fut'
                          : healthy
                            ? 'Rendben'
                            : 'Hiba észlelve'
                      return (
                        <>
                          <span className={`status-pill ${healthy ? 'is-online' : 'is-offline'}`}>
                            {pillLabel}
                          </span>
                          {health?.obsRunning ? (
                            <small className="settings-feedback">
                              Rendszerhang: {health.desktopAudioHealthy ? 'OK' : 'Hiba'} • Mikrofon: {health.micAudioHealthy ? 'OK' : 'Hiba'} • Replay Buffer: {health.replayBufferActive === false ? 'Inaktív' : health.replayBufferActive === true ? 'Aktív' : 'Ismeretlen'}
                            </small>
                          ) : null}
                          {health?.issues.map((issue) => (
                            <small key={`${issue.category}-${issue.summary}`} className="settings-feedback is-error">
                              • {issue.summary}
                            </small>
                          ))}
                          {health?.lastSilentClipName ? (
                            <small className="settings-feedback is-error">
                              Utolsó néma klip: {health.lastSilentClipName}
                            </small>
                          ) : null}
                          <div className="settings-button-row">
                            <button
                              type="button"
                              className="secondary-button"
                              onClick={() => void handleCheckObsHealth()}
                              disabled={checkingObsHealth || restartingObs}
                            >
                              {checkingObsHealth ? 'Ellenőrzés…' : 'Ellenőrzés most'}
                            </button>
                            <button
                              type="button"
                              className="secondary-button"
                              onClick={() => void handleRestartObs()}
                              disabled={restartingObs || checkingObsHealth}
                            >
                              {restartingObs ? 'Újraindítás…' : 'OBS újraindítása'}
                            </button>
                          </div>
                          {obsHealthMessage ? <small className="settings-feedback">{obsHealthMessage}</small> : null}
                          {obsHealthError ? <small className="settings-feedback is-error">{obsHealthError}</small> : null}
                        </>
                      )
                    })()}
                  </div>
                  ) : null}
                </>
              ) : null}
              {systemInfo?.micResumeGuard?.isSupported ? (
                <div className="info-card">
                  <span>Alvás utáni mikrofon-védelem</span>
                  <span className={`status-pill ${systemInfo.micResumeGuard.isRunning ? 'is-online' : 'is-offline'}`}>
                    {systemInfo.micResumeGuard.isRunning
                      ? `Aktív (${systemInfo.micResumeGuard.trackedUsbMicCount} USB mikrofon)`
                      : 'Inaktív'}
                  </span>
                  {systemInfo.micResumeGuard.lastMessage ? (
                    <small className="settings-feedback">{systemInfo.micResumeGuard.lastMessage}</small>
                  ) : null}
                  <div className="settings-button-row">
                    <button
                      type="button"
                      className="secondary-button"
                      onClick={() => void handleRecoverMic()}
                      disabled={recoveringMic}
                    >
                      {recoveringMic ? 'Ellenőrzés…' : 'Ellenőrzés most'}
                    </button>
                  </div>
                  {micGuardMessage ? <small className="settings-feedback">{micGuardMessage}</small> : null}
                  {micGuardError ? <small className="settings-feedback is-error">{micGuardError}</small> : null}
                </div>
              ) : null}
              <div className="info-card">
                <span>Aktuális mappa / Render lista</span>
                <strong>{workspace?.currentFolderLabel ?? 'Root'} • {workspace?.readyClipLabel ?? '0 klip'}</strong>
              </div>
              <div className="info-card">
                <span>FFmpeg (renderelés és bélyegképek)</span>
                <span className={`status-pill ${systemInfo?.ffmpegAvailable ? 'is-online' : 'is-offline'}`}>
                  {systemInfo === undefined
                    ? 'Ellenőrzés…'
                    : systemInfo.ffmpegAvailable
                      ? 'Telepítve'
                      : 'Hiányzik'}
                </span>
                {systemInfo && !systemInfo.ffmpegAvailable ? (
                  <div className="settings-button-row">
                    <button
                      type="button"
                      className="primary-button"
                      onClick={() => void handleInstallFfmpeg()}
                      disabled={installingFfmpeg}
                    >
                      {installingFfmpeg ? 'FFmpeg telepítése…' : 'FFmpeg gyors telepítése'}
                    </button>
                  </div>
                ) : null}
                {ffmpegStatusMessage ? <small className="settings-feedback">{ffmpegStatusMessage}</small> : null}
                {ffmpegError ? <small className="settings-feedback is-error">{ffmpegError}</small> : null}
              </div>
            </div>

            <div className="settings-card-panel">
              <h3>GitHub frissítés</h3>
              <p className="settings-feedback">
                Ellenőrizheted az új kiadásokat GitHubon, és egy kattintással letöltheted, majd újraindíthatod a programot.
              </p>
              <div className="settings-button-row">
                <button
                  type="button"
                  className="secondary-button"
                  onClick={() => void handleCheckUpdate()}
                  disabled={checkingUpdate || applyingUpdate}
                >
                  {checkingUpdate ? 'Ellenőrzés…' : 'Frissítés keresése'}
                </button>
                {updateCheck?.updateAvailable && updateCheck.canApply ? (
                  <button
                    type="button"
                    className="primary-button"
                    onClick={() => void handleApplyUpdate()}
                    disabled={applyingUpdate}
                  >
                    {applyingUpdate ? 'Frissítés folyamatban…' : 'Frissítés letöltése és újraindítás'}
                  </button>
                ) : null}
              </div>
              {updateStatus ? <p className="settings-feedback">{updateStatus}</p> : null}
              {updateCheck?.warning ? <p className="settings-feedback is-error">{updateCheck.warning}</p> : null}
              {updateError ? <p className="settings-feedback is-error">{updateError}</p> : null}
            </div>

            {mode !== 'medal' ? (
              <div className="settings-card-panel">
                <h3>Háttérfolyamat</h3>
                <p className="settings-feedback">
                  {mode === 'builtin'
                    ? 'Ha a program a háttérben fut, innen bármikor leállíthatod a szervert, a rögzítőt és a szortírozót.'
                    : 'Ha OBS módban a háttérben fut a program, innen bármikor leállíthatod a szervert és a szortírozót.'}
                </p>
                <div className="settings-button-row">
                  <button
                    type="button"
                    className="secondary-button"
                    onClick={() => void handleShutdown()}
                    disabled={shuttingDown || applyingUpdate}
                  >
                    {shuttingDown ? 'Leállítás…' : 'Program leállítása'}
                  </button>
                </div>
              </div>
            ) : null}
          </aside>
        </div>
      )}
    </section>
  )
}
