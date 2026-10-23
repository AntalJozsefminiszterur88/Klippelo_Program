import type { ClipItemDto, SaveAnnotationRequest, WorkspaceStateDto } from '../api/contracts'

interface ClipActionsOptions {
  workspace: WorkspaceStateDto | undefined
  contextClip: ClipItemDto | undefined
  closeContextMenu: () => void
  pendingDeletedSelectionRef: { current: string | null | undefined }
  saveAnnotation: (request: SaveAnnotationRequest) => Promise<void>
  clearAnnotation: (relativePath: string) => Promise<void>
  deleteClip: (relativePath: string) => Promise<void>
}

export function useClipActions({ workspace, contextClip, closeContextMenu, pendingDeletedSelectionRef,
  saveAnnotation, clearAnnotation, deleteClip,
}: ClipActionsOptions) {
  async function handleRenameClip() {
    const clip = contextClip
    if (!clip) {
      return
    }

    closeContextMenu()
    const currentClipName = clip.assignedName ?? clip.defaultDisplayName
    const nextName = window.prompt('Új klipnév', currentClipName)

    if (nextName === null) {
      return
    }

    const trimmedName = nextName.trim()
    if (!trimmedName || trimmedName === currentClipName) {
      return
    }

    try {
      if (trimmedName === clip.defaultDisplayName && clip.assignedName) {
        await clearAnnotation(clip.relativePath)
        return
      }

      await saveAnnotation({
        relativePath: clip.relativePath,
        customName: trimmedName,
        uploaderTagId: clip.uploaderTagId,
        subjectTagId: clip.subjectTagId,
      })
    } catch (error) {
      window.alert(error instanceof Error ? error.message : 'Nem sikerült átnevezni a klipet.')
    }
  }

  async function confirmAndDeleteClip(clip: ClipItemDto) {
    closeContextMenu()
    const confirmed = window.confirm(`A kukába helyezed ezt a klipet? Onnan később visszaállíthatod.\n\n${clip.fileName}`)
    if (!confirmed) {
      return
    }

    const deletedClipIndex = workspace?.clips.findIndex(
      (candidate) => candidate.relativePath === clip.relativePath,
    ) ?? -1
    const leftNeighbor = deletedClipIndex > 0 ? workspace?.clips[deletedClipIndex - 1] : null
    const rightNeighbor =
      deletedClipIndex >= 0 ? workspace?.clips[deletedClipIndex + 1] ?? null : null

    pendingDeletedSelectionRef.current =
      leftNeighbor?.relativePath ?? rightNeighbor?.relativePath ?? null

    try {
      await deleteClip(clip.relativePath)
    } catch (error) {
      pendingDeletedSelectionRef.current = undefined
      window.alert(error instanceof Error ? error.message : 'Nem sikerült törölni a klipet.')
    }
  }

  async function handleDeleteClip() {
    const clip = contextClip
    if (!clip) {
      return
    }

    await confirmAndDeleteClip(clip)
  }

  return { handleRenameClip, confirmAndDeleteClip, handleDeleteClip }
}
