import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import type { ClipItemDto, MergeResultDto } from '../api/contracts'
import { fetchMergeUndo, mergeClips, previewMerge, undoMerge } from '../api/client'
import { formatSeconds } from '../lib/trim'

export function useClipMerge(onMerged: (result: MergeResultDto) => void, onUndone: () => void) {
  const client = useQueryClient()
  const [active, setActive] = useState(false)
  const [selected, setSelected] = useState<ClipItemDto[]>([])
  const [customName, setCustomName] = useState('')
  const [message, setMessage] = useState<string | null>(null)
  const [selectionError, setSelectionError] = useState<string | null>(null)
  const [previewPaths, setPreviewPaths] = useState<string[]>([])
  const paths = selected.map(c => c.relativePath).sort()
  const selectionKey = JSON.stringify(paths)
  useEffect(() => {
    const timer = window.setTimeout(() => setPreviewPaths(JSON.parse(selectionKey)), 350)
    return () => window.clearTimeout(timer)
  }, [selectionKey])
  const preview = useQuery({
    queryKey: ['merge-preview', previewPaths],
    queryFn: ({ signal }) => previewMerge({ relativePaths: previewPaths }, signal),
    enabled: active && previewPaths.length >= 2,
    retry: false,
    gcTime: 0,
    staleTime: Infinity,
    refetchOnWindowFocus: false,
  })
  const history = useQuery({ queryKey: ['merge-undo'], queryFn: fetchMergeUndo, refetchInterval: 5000 })
  const refresh = async () => {
    await Promise.all([
      client.invalidateQueries({ queryKey: ['workspace'] }),
      client.invalidateQueries({ queryKey: ['merge-undo'] }),
    ])
  }
  const merge = useMutation({
    mutationFn: mergeClips,
    onSuccess: async result => {
      setActive(false)
      setSelected([])
      setMessage(`Az összevonás elkészült (${formatSeconds(result.outputDurationSeconds)}). ${result.warnings.join(' ')}`)
      onMerged(result)
      await refresh()
    },
  })
  const undo = useMutation({
    mutationFn: undoMerge,
    onSuccess: async () => {
      setSelected([])
      setMessage('Az összevonás visszavonva. Az eredeti klipek visszaálltak, az összevont videó a lomtárba került.')
      onUndone()
      await refresh()
    },
  })
  const working = merge.isPending || undo.isPending
  const previewCurrent = selectionKey === JSON.stringify(previewPaths)
  function clearSelection() {
    if (working) return
    setSelected([])
    setSelectionError(null)
    merge.reset()
  }
  function toggle() {
    if (working) return
    clearSelection()
    setCustomName('')
    setActive(!active)
    setMessage(null)
  }
  function toggleClip(clip: ClipItemDto) {
    if (working) return
    setSelectionError(null)
    merge.reset()
    if (selected.some(c => c.relativePath === clip.relativePath)) {
      setSelected(selected.filter(c => c.relativePath !== clip.relativePath))
      return
    }
    if (selected.length >= 24) { setSelectionError('Egyszerre legfeljebb 24 klipet jelölj ki.'); return }
    setSelected([...selected, clip])
  }
  return {
    active, selected, customName, setCustomName, message, working, preview,
    previewCurrent, history, merge, undo, toggle, toggleClip, clearSelection,
    error: selectionError ?? (merge.error ?? undo.error ?? (previewCurrent ? preview.error : null))?.message,
    submit: () => merge.mutate({ relativePaths: paths, customName: customName.trim() || undefined }),
  }
}

export type ClipMergeState = ReturnType<typeof useClipMerge>
