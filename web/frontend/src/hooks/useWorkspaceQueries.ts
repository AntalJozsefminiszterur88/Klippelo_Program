import { useQuery } from '@tanstack/react-query'
import { fetchWorkspace, fetchExportProgress, fetchTags } from '../api/client'

export const clipsPerPage = 42

export function useWorkspaceQueries(currentFolder: string | null, currentPage: number) {
  const workspaceQuery = useQuery({
    queryKey: ['workspace', currentFolder ?? 'root', currentPage],
    queryFn: () => fetchWorkspace(currentFolder, currentPage, clipsPerPage),
  })

  const workspace = workspaceQuery.data

  const exportProgressQuery = useQuery({
    queryKey: ['export-progress'],
    queryFn: fetchExportProgress,
    refetchInterval: 500,
  })
  const exportProgress = exportProgressQuery.data
  const { data: tags = [] } = useQuery({
    queryKey: ['tags', workspace?.settings.serverUrl],
    queryFn: async () => {
      const serverUrl = workspace?.settings.serverUrl
      if (!serverUrl) return []
      return fetchTags(serverUrl)
    },
    enabled: !!workspace?.settings.serverUrl,
  })

  return { workspaceQuery, workspace, exportProgress, tags }
}
