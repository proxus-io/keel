// TanStack Query hooks of the runtime dashboard endpoints. Every write refreshes the list (navigation, list page) and the record.

import { keepPreviousData, useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query'
import { useKeel } from '../../context'
import type { DashboardQueryRequest, DashboardRecord } from '../model/wire'
import { dashboardKeys, dashboardsApi, type DashboardWrite } from './dashboardsApi'

/** Dashboards the caller can see (runtime and code), plus whether they may create / share. Quiet when the server serves none. */
export const useDashboards = (enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: dashboardKeys.list(),
    queryFn: ({ signal }) => dashboardsApi(client).list(signal),
    enabled,
    staleTime: 30_000,
    retry: false,
  })
}

/** One runtime dashboard (undefined id: disabled, e.g. a new dashboard). */
export const useDashboard = (id: string | undefined) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: dashboardKeys.one(id ?? ''),
    queryFn: ({ signal }) => dashboardsApi(client).get(id as string, signal),
    enabled: !!id,
    retry: false,
  })
}

export const useDashboardVersions = (id: string | undefined, enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: dashboardKeys.versions(id ?? ''),
    queryFn: ({ signal }) => dashboardsApi(client).versions(id as string, signal),
    enabled: !!id && enabled,
  })
}

export const useDashboardVersion = (id: string | undefined, version: number | null) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: dashboardKeys.version(id ?? '', version ?? 0),
    queryFn: ({ signal }) => dashboardsApi(client).version(id as string, version as number, signal),
    enabled: !!id && version !== null,
    staleTime: Infinity,
  })
}

const settle = async (queryClient: QueryClient, record?: DashboardRecord | null, removedId?: string) => {
  if (record) queryClient.setQueryData(dashboardKeys.one(record.id), record)
  if (removedId) queryClient.removeQueries({ queryKey: dashboardKeys.one(removedId) })
  await queryClient.invalidateQueries({ queryKey: dashboardKeys.list() })
  if (record) await queryClient.invalidateQueries({ queryKey: dashboardKeys.versions(record.id) })
}

export type DashboardMutation =
  | { kind: 'create'; body: Omit<DashboardWrite, 'message'> }
  | { kind: 'update'; id: string; version: number; body: DashboardWrite }
  | { kind: 'delete'; id: string; version: number }
  | { kind: 'restore'; id: string; version: number; current: number }
  | { kind: 'duplicate'; id: string; title?: string }
  | { kind: 'fromCode'; codeId: string }

/** Every dashboard write in one mutation (create, update with If-Match, delete, restore, duplicate, editable copy of a code dashboard). */
export const useDashboardMutation = () => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: async (m: DashboardMutation): Promise<DashboardRecord | null> => {
      const api = dashboardsApi(client)
      switch (m.kind) {
        case 'create':
          return api.create(m.body)
        case 'update':
          return api.update(m.id, m.version, m.body)
        case 'delete':
          await api.remove(m.id, m.version)
          return null
        case 'restore':
          return api.restore(m.id, m.version, m.current)
        case 'duplicate':
          return api.duplicate(m.id, m.title)
        case 'fromCode':
          return api.fromCode(m.codeId)
      }
    },
    onSuccess: (record, m) => settle(queryClient, record, m.kind === 'delete' ? m.id : undefined),
  })
}

/** Runs widget queries as the caller (builder preview); keeps the previous result while the next one loads. */
export const useDashboardQuery = (request: DashboardQueryRequest | null) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: dashboardKeys.query(request ?? { time: { from: '' }, queries: [] }),
    queryFn: ({ signal }) => dashboardsApi(client).query(request as DashboardQueryRequest, signal),
    enabled: !!request && request.queries.length > 0,
    placeholderData: keepPreviousData,
    retry: false,
    staleTime: 5_000,
  })
}
