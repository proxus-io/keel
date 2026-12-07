import { keepPreviousData, useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useMeta } from '../api/hooks'
import { useKeel } from '../context'
import { alarmsApi, type AlarmDetail, type AlarmFilter, type AlarmsMeta } from './alarmModel'

/** Query keys of the alarm API (all under `['keel','alarms']`: live alarm events and resets invalidate them together). */
export const alarmKeys = {
  all: ['keel', 'alarms'] as const,
  summary: () => ['keel', 'alarms', 'summary'] as const,
  list: (filter: AlarmFilter) => ['keel', 'alarms', 'list', filter] as const,
  detail: (id: string) => ['keel', 'alarms', 'detail', id] as const,
}

/** The caller's visible alarm rules (`meta.alarms`); undefined when the caller has none or the server serves no alarms. */
export const useAlarmsMeta = (): AlarmsMeta | undefined => useMeta().data?.alarms

/** The bell's summary (counts and newest open alarms); refreshed by live events, and every minute as a fallback. */
export const useAlarmSummary = (enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: alarmKeys.summary(),
    queryFn: ({ signal }) => alarmsApi(client).summary(signal),
    enabled,
    refetchInterval: 60_000,
    refetchIntervalInBackground: false,
  })
}

/** Pages of alarms matching `filter` (keyset paging: "Load more"). */
export const useAlarmList = (filter: AlarmFilter, enabled = true) => {
  const { client } = useKeel()
  return useInfiniteQuery({
    queryKey: alarmKeys.list(filter),
    queryFn: ({ pageParam, signal }) => alarmsApi(client).list(filter, pageParam, signal),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.next,
    placeholderData: keepPreviousData,
    enabled,
  })
}

/** One alarm with its timeline (null id: nothing). */
export const useAlarmDetail = (id: string | null) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: alarmKeys.detail(id ?? ''),
    queryFn: ({ signal }) => alarmsApi(client).get(id ?? '', signal),
    enabled: id !== null,
  })
}

export type AlarmCommand =
  | { kind: 'ack'; id: string; comment?: string | null }
  | { kind: 'shelve'; id: string; minutes: number; comment?: string | null }
  | { kind: 'unshelve'; id: string; comment?: string | null }
  | { kind: 'comment'; id: string; comment: string }

/** Acknowledge / shelve / unshelve / comment; the answer replaces the cached detail and every alarm query refetches. */
export const useAlarmCommand = () => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (command: AlarmCommand): Promise<AlarmDetail> => {
      const api = alarmsApi(client)
      switch (command.kind) {
        case 'ack':
          return api.acknowledge(command.id, command.comment)
        case 'shelve':
          return api.shelve(command.id, command.minutes, command.comment)
        case 'unshelve':
          return api.unshelve(command.id, command.comment)
        default:
          return api.comment(command.id, command.comment)
      }
    },
    onSuccess: (detail) => {
      queryClient.setQueryData(alarmKeys.detail(detail.alarm.id), detail)
      void queryClient.invalidateQueries({ queryKey: alarmKeys.all })
    },
  })
}

/** Marks every alarm raised so far as read (the bell's badge resets). */
export const useMarkAlarmsSeen = () => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: () => alarmsApi(client).markSeen(),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: alarmKeys.summary() }),
  })
}
