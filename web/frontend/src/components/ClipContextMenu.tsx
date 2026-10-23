import { forwardRef } from 'react'

interface ClipContextMenuProps {
  x: number
  y: number
  disabled: boolean
  onRename: () => void
  onDelete: () => void
}

export const ClipContextMenu = forwardRef<HTMLDivElement, ClipContextMenuProps>(
  function ClipContextMenu({ x, y, disabled, onRename, onDelete }, ref) {
    return (
      <div ref={ref} className="clip-context-menu card" style={{ top: y, left: x }} role="menu">
        <button className="clip-context-action" onClick={onRename} disabled={disabled} role="menuitem">Átnevezés</button>
        <button className="clip-context-action clip-context-action-danger" onClick={onDelete} disabled={disabled} role="menuitem">Kukába helyezés</button>
      </div>
    )
  },
)
