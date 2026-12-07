import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useKeel } from '../context'
import { fileNameOf, ifMatch, type KeelClient } from './client'
import type {
  NextRuns,
  NotificationPage,
  Recurrence,
  Schedule,
  ScheduleInfo,
  ScheduleInput,
  ScheduleList,
  ScheduleRunResult,
} from './schedulesTypes'

const seg = (value: string) => encodeURIComponent(value)

/** The query string of `GET /api/notifications` (empty values omitted). */
export const notificationsQuery = (query: { take?: number; cursor?: string | null; unread?: boolean }): string => {
  const params = new URLSearchParams()
  if (query.take) params.set('take', String(query.take))
  if (query.cursor) params.set('cursor', query.cursor)
  if (query.unread) params.set('unread', 'true')
  return params.size ? `?${params}` : ''
}

/** Scheduled reports, subscriptions and notification requests of a {@link KeelClient}. */
export const schedulesApi = (client: KeelClient) => ({
  info: async (signal?: AbortSignal): Promise<ScheduleInfo> =>
    (await client.send('GET', '/schedules/info', undefined, signal)).json() as Promise<ScheduleInfo>,
  list: async (scope: 'mine' | 'tenant', signal?: AbortSignal): Promise<ScheduleList> =>
    (await client.send('GET', `/schedules?scope=${scope}`, undefined, signal)).json() as Promise<ScheduleList>,
  get: async (id: string, signal?: AbortSignal): Promise<Schedule> =>
    (await client.send('GET', `/schedules/${seg(id)}`, undefined, signal)).json() as Promise<Schedule>,
  create: async (input: ScheduleInput): Promise<Schedule> =>
    (await client.send('POST', '/schedules', input)).json() as Promise<Schedule>,
  update: async (id: string, version: number, input: ScheduleInput): Promise<Schedule> =>
    (await client.send('PUT', `/schedules/${seg(id)}`, input, undefined, ifMatch(String(version)))).json() as Promise<Schedule>,
  remove: async (id: string): Promise<void> => {
    await client.send('DELETE', `/schedules/${seg(id)}`)
  },
  run: async (id: string): Promise<ScheduleRunResult> =>
    (await client.send('POST', `/schedules/${seg(id)}/run`)).json() as Promise<ScheduleRunResult>,
  setPaused: async (id: string, paused: boolean): Promise<Schedule> =>
    (await client.send('POST', `/schedules/${seg(id)}/${paused ? 'pause' : 'resume'}`)).json() as Promise<Schedule>,
  nextRuns: async (recurrence: Recurrence, signal?: AbortSignal): Promise<NextRuns> =>
    (await client.send('POST', '/schedules/next-runs', { recurrence }, signal)).json() as Promise<NextRuns>,
  notifications: async (query: { take?: number; cursor?: string | null; unread?: boolean }, signal?: AbortSignal): Promise<NotificationPage> =>
    (await client.send('GET', `/notifications${notificationsQuery(query)}`, undefined, signal)).json() as Promise<NotificationPage>,
  markRead: async (body: { ids?: string[]; all?: boolean }): Promise<void> => {
    await client.send('POST', '/notifications/read', body)
  },
  removeNotification: async (id: string): Promise<void> => {
    await client.send('DELETE', `/notifications/${seg(id)}`)
  },
  /** A report file (the caller's own, `GET /api/files/{id}`). */
  download: async (fileId: string, fallbackName: string): Promise<{ blob: Blob; fileName: string }> => {
    const response = await client.send('GET', `/files/${seg(fileId)}`, undefined, undefined, { Accept: '*/*' })
    return { blob: await response.blob(), fileName: fileNameOf(response.headers.get('Content-Disposition')) ?? fallbackName }
  },
})

export const scheduleKeys = {
  all: ['keel', 'schedules'] as const,
  info: ['keel', 'schedules', 'info'] as const,
  list: (scope: 'mine' | 'tenant') => ['keel', 'schedules', 'list', scope] as const,
  notifications: ['keel', 'notifications'] as const,
}

/** What the caller may do with schedules; `data` stays undefined when schedules are off (404) or the request failed. */
export const useScheduleInfo = () => {
  const { client } = useKeel()
  return useQuery({
    queryKey: scheduleKeys.info,
    queryFn: ({ signal }) => schedulesApi(client).info(signal),
    staleTime: 300_000,
    retry: false,
  })
}

/** True when the "Schedule…" / "Notify me…" entries should be offered (schedules on, creation allowed, not view-as). */
export const useCanSchedule = (): boolean => {
  const { readOnly } = useKeel()
  const info = useScheduleInfo()
  return !readOnly && info.data?.canCreate === true
}

export const useSchedules = (scope: 'mine' | 'tenant', enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: scheduleKeys.list(scope),
    queryFn: ({ signal }) => schedulesApi(client).list(scope, signal),
    enabled,
    staleTime: 15_000,
  })
}

export type ScheduleWrite =
  | { kind: 'create'; input: ScheduleInput }
  | { kind: 'update'; id: string; version: number; input: ScheduleInput }
  | { kind: 'delete'; id: string }
  | { kind: 'pause' | 'resume'; id: string }

/** Create / update / delete / pause / resume; the schedule lists refresh afterwards. */
export const useWriteSchedule = () => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: async (write: ScheduleWrite): Promise<Schedule | null> => {
      const api = schedulesApi(client)
      switch (write.kind) {
        case 'create': return api.create(write.input)
        case 'update': return api.update(write.id, write.version, write.input)
        case 'pause': return api.setPaused(write.id, true)
        case 'resume': return api.setPaused(write.id, false)
        default:
          await api.remove(write.id)
          return null
      }
    },
    onSuccess: () => queryClient.invalidateQueries({ queryKey: scheduleKeys.all }),
  })
}

/** Run now (as the owner); lists and notifications refresh afterwards. */
export const useRunSchedule = () => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => schedulesApi(client).run(id),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: scheduleKeys.all })
      await queryClient.invalidateQueries({ queryKey: scheduleKeys.notifications })
    },
  })
}

/** The caller's newest notifications, polled every minute while `enabled`. */
export const useNotifications = (enabled: boolean, take = 30) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: [...scheduleKeys.notifications, take],
    queryFn: ({ signal }) => schedulesApi(client).notifications({ take }, signal),
    enabled,
    refetchInterval: 60_000,
    staleTime: 30_000,
    retry: false,
  })
}

export const useMarkNotifications = () => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (body: { ids?: string[]; all?: boolean } | { remove: string }) =>
      'remove' in body ? schedulesApi(client).removeNotification(body.remove) : schedulesApi(client).markRead(body),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: scheduleKeys.notifications }),
  })
}
