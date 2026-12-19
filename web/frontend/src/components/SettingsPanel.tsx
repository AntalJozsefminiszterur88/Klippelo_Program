import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import {
  applyUpdate,
  checkForUpdate,
  checkSystemHealth,
  fetchSystemInfo,
  pickFolder,
  shutdownApp,
} from '../api/client'
import type {
  ClipSourceMode,
  SettingsDto,
  UpdateCheckDto,
  WorkspaceStateDto,
} from '../api/contracts'

interface SettingsPanelProps {
  settings: SettingsDto
  workspace?: WorkspaceStateDto
  isSaving: boolean
  onChange: (settings: SettingsDto) => void
  onCancel: () => void
  onSave: () => void
}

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
  isSaving,
  onChange,
  onCancel,
  onSave,
}: SettingsPanelProps) {
  const [updateCheck, setUpdateCheck] = useState<UpdateCheckDto | null>(null)
  const [updateStatus, setUpdateStatus] = useState<string | null>(null)
  const [updateError, setUpdateError] = useState<string | null>(null)
  const [checkingUpdate, setCheckingUpdate] = useState(false)
  const [applyingUpdate, setApplyingUpdate] = useState(false)
  const [pickingField, setPickingField] = useState<string | null>(null)
  const [shuttingDown, setShuttingDown] = useState(false)

  const systemInfoQuery = useQuery({
    queryKey: ['system-info'],
    queryFn: fetchSystemInfo,
    refetchInterval: 3000,
  })

  const systemInfo = systemInfoQuery.data
  const isWindows = systemInfo?.platform === 'windows'
  const mode: ClipSourceMode = settings.clipSourceMode === 'medal' ? 'medal' : 'obs'

  function update<K extends keyof SettingsDto>(key: K, value: SettingsDto[K]) {
    onChange({ ...settings, [key]: value })
  }

  function handleModeChange(nextMode: ClipSourceMode) {
    onChange({ ...settings, clipSourceMode: nextMode })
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
      const result = await applyUpdate()
      setUpdateStatus(result.message)

      window.setTimeout(() => {
        const startedAt = Date.now()
        const timer = window.setInterval(async () => {
          if (Date.now() - startedAt > 90000) {
            window.clearInterval(timer)
            setApplyingUpdate(false)
            setUpdateError('A szerver újraindítása túllépte az időkorlátot. Frissítsd az oldalt kézzel.')
            return
          }

          const healthy = await checkSystemHealth()
          if (healthy) {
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
          <h2>Klippelő mód, mappák és frissítés</h2>
          <p className="muted">
            Válaszd ki, hogy OBS Studio vagy Medal.tv klipeket használsz, állítsd be a mappákat,
            és innen ellenőrizheted a GitHub frissítéseket is.
          </p>
        </div>
        <div className="settings-actions">
          <button className="secondary-button" onClick={onCancel} disabled={applyingUpdate}>Mégse</button>
          <button className="primary-button" onClick={onSave} disabled={isSaving || applyingUpdate}>
            Mentés és vissza
          </button>
        </div>
      </div>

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
            <span>Export mappa</span>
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
          </label>

          <label className="field">
            <span>Hash / Feltöltő API URL</span>
            <input
              value={settings.serverUrl}
              onChange={(event) => update('serverUrl', event.target.value)}
              placeholder="https://umkgl.duckdns.org"
            />
          </label>
        </article>

        <aside className="settings-summary">
          <div className="settings-card-panel">
            <h3>{mode === 'obs' ? 'Rendszer és szortírozó' : 'Rendszer'}</h3>
            <div className="info-card">
              <span>Felismert rendszer</span>
              <strong>
                {systemInfo
                  ? `${formatPlatformLabel(systemInfo.platform)} • v${systemInfo.version} (${systemInfo.installMode === 'git' ? 'Git repó' : 'Release'})`
                  : 'Betöltés…'}
              </strong>
            </div>
            {mode === 'obs' ? (
              <>
                <div className="info-card">
                  <span>OBS szortírozó állapota</span>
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
              </>
            ) : null}
            <div className="info-card">
              <span>Aktuális mappa / Render lista</span>
              <strong>{workspace?.currentFolderLabel ?? 'Root'} • {workspace?.readyClipLabel ?? '0 klip'}</strong>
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

          {mode === 'obs' ? (
            <div className="settings-card-panel">
              <h3>Háttérfolyamat</h3>
              <p className="settings-feedback">
                Ha OBS módban a háttérben fut a program, innen bármikor leállíthatod a szervert és a szortírozót.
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
    </section>
  )
}
