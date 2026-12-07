import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useKeel } from '../context'
import { ifMatch, type KeelClient } from './client'
import type {
  BusinessTime, BusinessTimeAnswers, BusinessTimeRequest, WorkCalendar, WorkCalendarInput, WorkCalendarList,
} from './calendarTypes'

const seg = (value: string) => encodeURIComponent(value)

/** Business time of one object (`/api/data/{entity}/{id}/business-time`): its zone, production day and shift. */
export const businessTimeApi = (client: KeelClient) => ({
  /** The object's business time at `at` (ISO instant; default now). 404 when the object is not readable. */
  get: async (entityId: string, id: string, at?: string, signal?: AbortSignal): Promise<BusinessTime> => {
    const query = at ? `?at=${seg(at)}` : ''
    return (await client.send('GET', `/data/${seg(entityId)}/${seg(id)}/business-time${query}`, undefined, signal)).json() as Promise<BusinessTime>
  },
  /** One calendar question about the object (production date, shift at, shifts between (≤ 62 days), working day). */
  ask: async <R extends BusinessTimeRequest>(entityId: string, id: string, request: R, signal?: AbortSignal): Promise<BusinessTimeAnswers[R['op']]> =>
    (await client.send('POST', `/data/${seg(entityId)}/${seg(id)}/business-time`, request, signal)).json() as Promise<BusinessTimeAnswers[R['op']]>,
})

/** Work calendars of the tenant (`/api/calendars`); writes take the calendar's `version` (If-Match). */
export const calendarsApi = (client: KeelClient) => ({
  list: async (signal?: AbortSignal): Promise<WorkCalendarList> =>
    (await client.send('GET', '/calendars', undefined, signal)).json() as Promise<WorkCalendarList>,
  get: async (name: string, signal?: AbortSignal): Promise<WorkCalendar> =>
    (await client.send('GET', `/calendars/${seg(name)}`, undefined, signal)).json() as Promise<WorkCalendar>,
  create: async (input: WorkCalendarInput): Promise<WorkCalendar> =>
    (await client.send('POST', '/calendars', input)).json() as Promise<WorkCalendar>,
  update: async (id: string, version: string | number, input: Omit<WorkCalendarInput, 'name'>): Promise<WorkCalendar> =>
    (await client.send('PUT', `/calendars/${seg(id)}`, input, undefined, ifMatch(String(version)))).json() as Promise<WorkCalendar>,
  remove: async (id: string, version: string | number): Promise<void> => {
    await client.send('DELETE', `/calendars/${seg(id)}`, undefined, undefined, ifMatch(String(version)))
  },
})

export const calendarKeys = {
  all: ['keel', 'calendars'] as const,
  list: () => ['keel', 'calendars', 'list'] as const,
  businessTime: (entityId: string, id: string) => ['keel', 'entity', entityId, 'business-time', id] as const,
}

/** The tenant's work calendars and whether the caller may manage them. */
export const useCalendars = (enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: calendarKeys.list(),
    queryFn: ({ signal }) => calendarsApi(client).list(signal),
    enabled,
    staleTime: 30_000,
    retry: false,
  })
}

/** The object's business time now, refreshed every minute (no retries: a 404 / 403 hides the line). */
export const useBusinessTime = (entityId: string, id: string, enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: calendarKeys.businessTime(entityId, id),
    queryFn: ({ signal }) => businessTimeApi(client).get(entityId, id, undefined, signal),
    enabled,
    retry: false,
    refetchInterval: 60_000,
    refetchIntervalInBackground: false,
    staleTime: 30_000,
  })
}

export type CalendarWrite =
  | { kind: 'create'; input: WorkCalendarInput }
  | { kind: 'update'; id: string; version: string | number; input: Omit<WorkCalendarInput, 'name'> }
  | { kind: 'delete'; id: string; version: string | number }

/** Create / update / delete a calendar; calendar lists and every business time are refreshed afterwards. */
export const useWriteCalendar = () => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: async (write: CalendarWrite): Promise<WorkCalendar | null> => {
      const api = calendarsApi(client)
      if (write.kind === 'create') return api.create(write.input)
      if (write.kind === 'update') return api.update(write.id, write.version, write.input)
      await api.remove(write.id, write.version)
      return null
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: calendarKeys.all })
      await queryClient.invalidateQueries({ queryKey: ['keel', 'entity'] })
    },
  })
}
