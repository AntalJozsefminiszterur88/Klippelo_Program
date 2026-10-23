import { useCallback, useEffect, useRef, useState, type MouseEvent } from 'react'
import type { ClipItemDto } from '../api/contracts'

type ClipContextMenuState = {
  clip: ClipItemDto
  x: number
  y: number
}

export function useClipContextMenu() {
  const [contextMenu, setContextMenu] = useState<ClipContextMenuState | null>(null)
  const contextMenuRef = useRef<HTMLDivElement | null>(null)
  const closeContextMenu = useCallback(() => setContextMenu(null), [])
  useEffect(() => {
    if (!contextMenu) {
      return
    }

    function handlePointerDown(event: PointerEvent) {
      if (contextMenuRef.current?.contains(event.target as Node)) {
        return
      }

      setContextMenu(null)
    }

    function handleKeyDown(event: KeyboardEvent) {
      if (event.key === 'Escape') {
        setContextMenu(null)
      }
    }

    function handleViewportChange() {
      setContextMenu(null)
    }

    window.addEventListener('pointerdown', handlePointerDown)
    window.addEventListener('keydown', handleKeyDown)
    window.addEventListener('resize', handleViewportChange)
    window.addEventListener('scroll', handleViewportChange, true)

    return () => {
      window.removeEventListener('pointerdown', handlePointerDown)
      window.removeEventListener('keydown', handleKeyDown)
      window.removeEventListener('resize', handleViewportChange)
      window.removeEventListener('scroll', handleViewportChange, true)
    }
  }, [contextMenu])

  function handleClipContextMenu(event: MouseEvent<HTMLButtonElement>, clip: ClipItemDto) {
    event.preventDefault()

    const padding = 12
    const menuWidth = 196
    const menuHeight = 116
    const x = Math.min(event.clientX, window.innerWidth - menuWidth - padding)
    const y = Math.min(event.clientY, window.innerHeight - menuHeight - padding)

    setContextMenu({
      clip,
      x: Math.max(padding, x),
      y: Math.max(padding, y),
    })
  }

  return { contextMenu, contextMenuRef, closeContextMenu, openContextMenu: handleClipContextMenu }
}
