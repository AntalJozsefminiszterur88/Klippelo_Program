import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import type { WorkspaceStateDto } from '../api/contracts'

function isEditableTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) {
    return false
  }

  return (
    target.isContentEditable ||
    target.tagName === 'INPUT' ||
    target.tagName === 'TEXTAREA' ||
    target.tagName === 'SELECT'
  )
}

export function useClipNavigation(workspace: WorkspaceStateDto | undefined, keyboardEnabled: boolean, closeContextMenu: () => void) {
  const [selectedClipPath, setSelectedClipPath] = useState<string | null>(null)
  const [autoplayClipPath, setAutoplayClipPath] = useState<string | null>(null)
  const pendingDeletedSelectionRef = useRef<string | null | undefined>(undefined)
  useEffect(() => {
    if (!workspace) {
      return
    }

    const stillExists = workspace.clips.some((clip) => clip.relativePath === selectedClipPath)
    if (stillExists) {
      pendingDeletedSelectionRef.current = undefined
      return
    }

    const preferredClipPath = pendingDeletedSelectionRef.current
    pendingDeletedSelectionRef.current = undefined

    const nextClip =
      (preferredClipPath
        ? workspace.clips.find((clip) => clip.relativePath === preferredClipPath)
        : null) ?? workspace.clips[0]

    if ((nextClip?.relativePath ?? null) !== selectedClipPath) {
      setSelectedClipPath(nextClip?.relativePath ?? null)
    }
  }, [workspace, selectedClipPath])

  const selectedClip = useMemo(
    () => workspace?.clips.find((clip) => clip.relativePath === selectedClipPath) ?? null,
    [selectedClipPath, workspace],
  )
  const currentClipIndex = useMemo(
    () => workspace?.clips.findIndex((clip) => clip.relativePath === selectedClipPath) ?? -1,
    [selectedClipPath, workspace],
  )
  const hasPreviousClip = currentClipIndex > 0
  const hasNextClip = workspace ? currentClipIndex >= 0 && currentClipIndex < workspace.clips.length - 1 : false

  const handleSelectAdjacentClip = useCallback((direction: -1 | 1) => {
    if (!workspace || currentClipIndex < 0) {
      return
    }

    const nextClip = workspace.clips[currentClipIndex + direction]
    if (!nextClip) {
      return
    }

    closeContextMenu()
    setAutoplayClipPath(nextClip.relativePath)
    setSelectedClipPath(nextClip.relativePath)
  }, [currentClipIndex, workspace, closeContextMenu])

  useEffect(() => {
    if (!keyboardEnabled) {
      return
    }

    function handleKeyDown(event: KeyboardEvent) {
      if (
        event.defaultPrevented ||
        event.repeat ||
        event.altKey ||
        event.ctrlKey ||
        event.metaKey ||
        isEditableTarget(event.target)
      ) {
        return
      }

      if (event.key === 'ArrowLeft') {
        event.preventDefault()
        handleSelectAdjacentClip(-1)
        return
      }

      if (event.key === 'ArrowRight') {
        event.preventDefault()
        handleSelectAdjacentClip(1)
      }
    }

    window.addEventListener('keydown', handleKeyDown)
    return () => window.removeEventListener('keydown', handleKeyDown)
  }, [handleSelectAdjacentClip, keyboardEnabled])

  return { selectedClip, selectedClipPath, setSelectedClipPath, autoplayClipPath, setAutoplayClipPath, pendingDeletedSelectionRef, hasPreviousClip, hasNextClip, handleSelectAdjacentClip }
}
