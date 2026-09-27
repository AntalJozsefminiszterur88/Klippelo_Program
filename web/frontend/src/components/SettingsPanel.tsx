import type { SettingsDto, WorkspaceStateDto } from '../api/contracts'

interface SettingsPanelProps {
  settings: SettingsDto
  workspace?: WorkspaceStateDto
  isSaving: boolean
  onChange: (settings: SettingsDto) => void
  onCancel: () => void
  onSave: () => void
}

export function SettingsPanel({
  settings,
  workspace,
  isSaving,
  onChange,
  onCancel,
  onSave,
}: SettingsPanelProps) {
  function update<K extends keyof SettingsDto>(key: K, value: SettingsDto[K]) {
    onChange({ ...settings, [key]: value })
  }

  return (
    <section className="settings-layout card">
      <div className="settings-hero">
        <div>
          <p className="eyebrow">Beállítások</p>
          <h2>Helyi mappák és export célpontok</h2>
          <p className="muted">
            Itt tudod átállítani az OBS forrásmappát, az export könyvtárat és a hash
            ellenőrző API címet. Mentés után visszavisz a klipnéző nézetre.
          </p>
        </div>
        <div className="settings-actions">
          <button className="secondary-button" onClick={onCancel}>Mégse</button>
          <button className="primary-button" onClick={onSave} disabled={isSaving}>Mentés és vissza</button>
        </div>
      </div>
      <div className="settings-grid">
        <article className="settings-form">
          <label className="field">
            <span>OBS forrásmappa</span>
            <input value={settings.sourceRootPath} onChange={(event) => update('sourceRootPath', event.target.value)} placeholder="/mnt/obs/replays" />
          </label>
          <label className="field">
            <span>Export mappa</span>
            <input value={settings.exportRootPath} onChange={(event) => update('exportRootPath', event.target.value)} placeholder="/mnt/exports" />
          </label>
          <label className="field">
            <span>Hash API URL</span>
            <input value={settings.serverUrl} onChange={(event) => update('serverUrl', event.target.value)} placeholder="http://api.umkgl.online:3000" />
          </label>
        </article>
        <aside className="settings-summary">
          <div className="info-card"><span>Aktuális mappa</span><strong>{workspace?.currentFolderLabel ?? 'OBS root'}</strong></div>
          <div className="info-card"><span>Render lista</span><strong>{workspace?.readyClipLabel ?? '0 klip készen áll renderelésre'}</strong></div>
          <div className="info-card"><span>Utolsó állapot</span><strong>{workspace?.statusMessage ?? 'Még nincs adat.'}</strong></div>
        </aside>
      </div>
    </section>
  )
}
