import type { MouseEvent, ReactNode } from 'react'
import type { ClipItemDto, WorkspaceStateDto } from '../api/contracts'
import { formatDateTime } from '../lib/formatters'
import { clipTitle } from '../lib/games'

interface ClipLibraryProps {
  workspace?: WorkspaceStateDto
  currentFolder: string | null
  allFoldersToken: string
  selectedClipPath: string | null
  currentPage: number
  totalPages: number
  isLoading: boolean
  error: Error | null
  onFolderOpen: (relativePath: string | null) => void
  mergeActive: boolean
  mergeSelectedPaths: string[]
  mergeTools: ReactNode
  mergeWorking: boolean
  onMergeSelect: (clip: ClipItemDto) => void
  onSelectClip: (relativePath: string) => void
  onOpenClip: (relativePath: string) => void
  onContextMenu: (event: MouseEvent<HTMLButtonElement>, clip: ClipItemDto) => void
  onPageChange: (page: number) => void
}

export function ClipLibrary({
  workspace,
  currentFolder,
  allFoldersToken,
  selectedClipPath,
  currentPage,
  totalPages,
  isLoading,
  error,
  onFolderOpen,
  mergeActive, mergeSelectedPaths, mergeTools, mergeWorking, onMergeSelect,
  onSelectClip,
  onOpenClip,
  onContextMenu,
  onPageChange,
}: ClipLibraryProps) {
  const preventFocusScroll = (event: MouseEvent<HTMLButtonElement>) => event.preventDefault()

  return (
    <section className="library-panel card">
      <div className="section-heading library-header">
        <div>
          <p className="eyebrow">Könyvtár</p>
          <h2>Videók és mappák</h2>
          <p className="muted">
            Az alsó sávból váltasz mappát, a kártyákból pedig azonnal a felső lejátszóba
            küldheted a kiválasztott klipet.
          </p>
        </div>
        <div className="library-tools">
          <div className="inline-badge">{workspace?.currentFolderLabel ?? 'OBS root'}</div>
          <button
            className="ghost-button"
            onMouseDown={preventFocusScroll}
            onClick={() => onFolderOpen(workspace?.parentFolderRelativePath ?? null)}
            disabled={!workspace?.canNavigateUp}
          >
            Egy szinttel feljebb
          </button>
        </div>
      </div>

      <div className="folder-strip">
        <button className={`folder-chip ${!currentFolder ? 'active' : ''}`} onMouseDown={preventFocusScroll} onClick={() => onFolderOpen(null)}>{workspace?.settings.clipSourceMode === 'medal' ? 'Medal root' : workspace?.settings.clipSourceMode === 'builtin' ? 'Klip root' : 'OBS root'}</button>
        <button className={`folder-chip ${currentFolder === allFoldersToken ? 'active' : ''}`} onMouseDown={preventFocusScroll} onClick={() => onFolderOpen(allFoldersToken)}>Összes</button>
        {workspace?.folders.map((folder) => (
          <button key={folder.relativePath} className={`folder-chip ${currentFolder === folder.relativePath ? 'active' : ''}`} onMouseDown={preventFocusScroll} onClick={() => onFolderOpen(folder.relativePath)}>{folder.name}</button>
        ))}
      </div>

      {error ? <div className="empty-state"><strong>Betöltési hiba</strong><p>{error.message}</p></div> : null}
      {isLoading && !workspace ? <div className="empty-state"><strong>Betöltés folyamatban</strong><p>A Klippelő Program most olvassa be a forrásmappát és a klipeket.</p></div> : null}
      {!error && workspace && !workspace.sourceRootAvailable ? <div className="empty-state"><strong>Forrásmappa szükséges</strong><p>{workspace.statusMessage}</p></div> : null}

      {mergeTools}
      <div className="clip-grid">
        {workspace?.clips.map((clip) => (
          <button
            key={clip.relativePath}
            className={`clip-card ${selectedClipPath === clip.relativePath ? 'selected' : ''} ${mergeSelectedPaths.includes(clip.relativePath) ? 'merge-selected' : ''}`}
            onMouseDown={preventFocusScroll}
            aria-pressed={mergeActive ? mergeSelectedPaths.includes(clip.relativePath) : selectedClipPath === clip.relativePath}
            disabled={mergeWorking}
            onClick={(event) => {
              if (mergeActive && (event.ctrlKey || event.metaKey || event.detail === 0)) onMergeSelect(clip)
              else onSelectClip(clip.relativePath)
            }}
            onDoubleClick={() => { if (!mergeActive) onOpenClip(clip.relativePath) }}
            onContextMenu={(event) => { if (mergeActive) event.preventDefault(); else onContextMenu(event, clip) }}
          >
            <div className="thumb-frame">
              <img src={clip.thumbnailUrl} alt={clipTitle(clip)} loading="lazy" />
              {mergeActive && mergeSelectedPaths.includes(clip.relativePath) && <span className="merge-check" aria-label="Összevonáshoz kijelölve">✓</span>}
              <span className={`status-dot ${clip.assignedName ? 'ready' : ''}`} />
            </div>
            <div className="clip-meta">
              <strong title={clip.fileName}>{clipTitle(clip)}</strong>
              <span>{formatDateTime(clip.modifiedAtUtc)}</span>
              <span>{clip.directoryRelativePath}</span>
            </div>
          </button>
        ))}
      </div>

      {totalPages > 1 ? (
        <div style={{ display: 'flex', justifyContent: 'center', gap: '8px', padding: '24px 0' }}>
          <button className="secondary-button" disabled={currentPage === 1} onClick={() => onPageChange(Math.max(1, currentPage - 1))}>Előző</button>
          <span style={{ display: 'flex', alignItems: 'center', margin: '0 12px', color: 'var(--text-soft)' }}>{currentPage} / {totalPages}</span>
          <button className="secondary-button" disabled={currentPage === totalPages} onClick={() => onPageChange(Math.min(totalPages, currentPage + 1))}>Következő</button>
        </div>
      ) : null}
    </section>
  )
}
