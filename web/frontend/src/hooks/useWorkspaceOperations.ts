import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { cancelExport, clearAnnotation, deleteClip, exportNamedClips, revertTrim, saveAnnotation, syncMetadata, trimClip, updateSettings } from '../api/client'
import type { ExportOperationDto } from '../api/contracts'
import { formatSeconds } from '../lib/trim'

export function useWorkspaceOperations(onSettingsSaved: () => void, onClipAction: () => void = () => {}) {
  const queryClient = useQueryClient()
  const [exportResult, setExportResult] = useState<ExportOperationDto | null>(null)
  const [trimMessage, setTrimMessage] = useState<string | null>(null)
  const saveSettingsMutation = useMutation({
    mutationFn: updateSettings,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
      await queryClient.invalidateQueries({ queryKey: ['system-info'] })
      onSettingsSaved()
    },
  })

  const saveAnnotationMutation = useMutation({
    mutationFn: saveAnnotation,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
      onClipAction()
    },
  })

  const clearAnnotationMutation = useMutation({
    mutationFn: clearAnnotation,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
      onClipAction()
    },
  })

  const deleteClipMutation = useMutation({
    mutationFn: deleteClip,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
      onClipAction()
    },
  })

  const syncMetadataMutation = useMutation({
    mutationFn: syncMetadata,
    onSuccess: async () => {
      // A szerver új tageket is kaphatott közben (pl. egy barát feltöltése után).
      await queryClient.invalidateQueries({ queryKey: ['tags'] })
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
    },
  })

  const exportMutation = useMutation({
    mutationFn: exportNamedClips,
    onSuccess: async (result) => {
      setExportResult(result)
      await queryClient.invalidateQueries({ queryKey: ['export-progress'] })
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
    },
    onError: (error) => window.alert(error instanceof Error ? error.message : 'Az export nem sikerült.'),
  })

  const cancelExportMutation = useMutation({
    mutationFn: cancelExport,
    onSuccess: (progress) => queryClient.setQueryData(['export-progress'], progress),
    onError: (error) => window.alert(error instanceof Error ? error.message : 'A leállítás nem sikerült.'),
  })

  const trimMutation = useMutation({
    mutationFn: trimClip,
    onMutate: () => setTrimMessage(null),
    onSuccess: async (result) => {
      setTrimMessage(`A vágás elkészült. Új hossz: ${formatSeconds(result.outputDurationSeconds)}.${result.canRevert ? ' Az eredeti megmaradt: a „Vágás visszavonása” gombbal visszaállítható.' : ''}`)
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
      onClipAction()
    },
  })

  const revertTrimMutation = useMutation({
    mutationFn: revertTrim,
    onMutate: () => setTrimMessage(null),
    onSuccess: async (result) => {
      setTrimMessage(`A vágás visszavonva. Az eredeti klip visszaállt (${formatSeconds(result.restoredDurationSeconds)}), a vágott változat a kukába került.`)
      await queryClient.invalidateQueries({ queryKey: ['workspace'] })
      onClipAction()
    },
  })

  return { saveSettingsMutation, saveAnnotationMutation, clearAnnotationMutation, deleteClipMutation, syncMetadataMutation, exportMutation, cancelExportMutation, trimMutation, revertTrimMutation, trimMessage, exportResult, setExportResult }
}
