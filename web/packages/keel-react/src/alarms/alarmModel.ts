import type { KeelClient } from '../api/client'

export type AlarmSeverity = 'info' | 'warning' | 'critical'
export type AlarmState = 'active' | 'acknowledged' | 'cleared' | 'closed'
export type AlarmCondition = 'above' | 'below' | 'outsideRange' | 'rateOfChange' | 'noData' | 'criteria'
export type AlarmEventKind = 'raise' | 'ack' | 'clear' | 'shelve' | 'unshelve' | 'comment' | 'close' | 'reraise'

/** One alarm as the caller sees it (`GET /api/alarms`): texts translated, unreadable values masked. */
export interface Alarm {
  id: string
  rule: string
  caption: string
  /** The rule's entity (telemetry or the criteria rule's entity). */
  entity: string
  /** The entity the alarm is about (scope object), e.g. the machine. */
  scopeEntity: string
  scopeId: string
  /** Display value of the scope object; null when the caller cannot read it. */
  scopeName: string | null
  severity: AlarmSeverity
  state: AlarmState
  condition: AlarmCondition
  message: string
  /** The measured value at the (last) raise, telemetry rules only. */
  value: number | null
  raisedAt: string
  lastRaisedAt: string
  clearedAt: string | null
  acknowledgedAt: string | null
  closedAt: string | null
  shelvedUntil: string | null
  shelved: boolean
  occurrences: number
  /** May the caller acknowledge, shelve and comment (false for closed alarms and under view-as). */
  canHandle: boolean
  version: string
  /** The scope object's business zone (present when the caller can read it): times are shown in it, with the zone as suffix. */
  timeZone?: string
}

export interface AlarmPage {
  items: Alarm[]
  next: string | null
}

export interface AlarmSummary {
  open: number
  active: number
  unacknowledged: number
  critical: number
  unread: number
  shelved: number
  truncated: boolean
  canHandle: boolean
  seenAt: string | null
  items: Alarm[]
}

export interface AlarmTimelineEvent {
  id: string
  at: string
  kind: AlarmEventKind
  user: string | null
  comment: string | null
  value: number | null
  shelvedUntil: string | null
}

export interface AlarmDetail {
  alarm: Alarm
  events: AlarmTimelineEvent[]
}

/** A visible rule of `meta.alarms` (trimmed per caller). */
export interface AlarmRuleMeta {
  id: string
  entity: string
  scopeEntity: string
  caption: string
  severity: AlarmSeverity
  condition: AlarmCondition
  /** Telemetry member watched by the rule (for the embedded trend chart). */
  member?: string
  /** Telemetry member holding the scope object id. */
  scope?: string
  canHandle: boolean
  /** The rule evaluates only during working time of the scope's calendar / during these shifts. */
  calendar?: 'workingTime'
  shifts?: string[]
}

export interface AlarmsMeta {
  canHandle: boolean
  rules: AlarmRuleMeta[]
}

/** Filters of `GET /api/alarms` (empty = all of the caller's visible alarms). */
export interface AlarmFilter {
  /** `open` = active, acknowledged and cleared. */
  states?: readonly (AlarmState | 'open')[]
  severities?: readonly AlarmSeverity[]
  rules?: readonly string[]
  scopeEntity?: string | null
  scope?: string | null
  shelved?: boolean | null
  take?: number
}

/** `event: alarm` of the change stream: never values or texts; `change` without id for per-object readers (refetch). */
export interface LiveAlarm {
  op: AlarmEventKind | 'change'
  id: string | null
  severity: AlarmSeverity | null
  self: boolean
}

const SEVERITIES: readonly AlarmSeverity[] = ['info', 'warning', 'critical']
const OPS: readonly LiveAlarm['op'][] = ['raise', 'ack', 'clear', 'shelve', 'unshelve', 'comment', 'close', 'reraise', 'change']

/** Validates an `alarm` event payload (untrusted input); null when malformed. */
export const parseLiveAlarm = (data: string): LiveAlarm | null => {
  try {
    const v = JSON.parse(data) as Record<string, unknown>
    if (!OPS.includes(v.op as LiveAlarm['op']) || typeof v.self !== 'boolean') return null
    const id = v.id === null ? null : typeof v.id === 'string' && v.id.length > 0 && v.id.length <= 64 ? v.id : undefined
    const severity = v.severity === null ? null : SEVERITIES.includes(v.severity as AlarmSeverity) ? (v.severity as AlarmSeverity) : undefined
    if (id === undefined || severity === undefined) return null
    if ((v.op === 'change') !== (id === null)) return null
    return { op: v.op as LiveAlarm['op'], id, severity, self: v.self }
  } catch {
    return null
  }
}

/** Should a live alarm pop up a toast: a new (or re-raised) critical alarm of someone else's making, toasts not muted. */
export const shouldToast = (alarm: LiveAlarm, muted: boolean): boolean =>
  !muted && !alarm.self && alarm.severity === 'critical' && (alarm.op === 'raise' || alarm.op === 'reraise')

/** The Mantine color of a severity (theme tokens: light and dark schemes, presets). */
export const severityColor = (severity: AlarmSeverity): string =>
  severity === 'critical' ? 'red' : severity === 'warning' ? 'orange' : 'blue'

/** The Mantine color of a state. */
export const stateColor = (state: AlarmState): string =>
  state === 'active' ? 'red' : state === 'acknowledged' ? 'yellow' : state === 'cleared' ? 'teal' : 'gray'

/** The bell's badge: unread open alarms (capped "99+"); null hides the badge. */
export const badgeText = (summary: Pick<AlarmSummary, 'unread'> | undefined): string | null =>
  !summary || summary.unread <= 0 ? null : summary.unread > 99 ? '99+' : String(summary.unread)

/** The query string of `GET /api/alarms`. */
export const alarmQueryString = (filter: AlarmFilter, cursor?: string | null): string => {
  const params = new URLSearchParams()
  if (filter.states?.length) params.set('state', [...new Set(filter.states)].join(','))
  if (filter.severities?.length) params.set('severity', [...new Set(filter.severities)].join(','))
  if (filter.rules?.length) params.set('rule', [...new Set(filter.rules)].join(','))
  if (filter.scopeEntity) params.set('scopeEntity', filter.scopeEntity)
  if (filter.scope) params.set('scope', filter.scope)
  if (filter.shelved !== undefined && filter.shelved !== null) params.set('shelved', String(filter.shelved))
  if (filter.take) params.set('take', String(filter.take))
  if (cursor) params.set('cursor', cursor)
  return params.size ? `?${params}` : ''
}

/** Shelve durations offered by the console (minutes). */
export const SHELVE_CHOICES = [15, 60, 240, 480, 1440] as const

const seg = (value: string) => encodeURIComponent(value)

/** The alarm requests of a {@link KeelClient}. Commands answer the alarm with its timeline. */
export const alarmsApi = (client: KeelClient) => {
  const json = async <T>(method: string, path: string, body?: unknown, signal?: AbortSignal): Promise<T> =>
    (await client.send(method, path, body, signal)).json() as Promise<T>
  return {
    list: (filter: AlarmFilter, cursor?: string | null, signal?: AbortSignal) =>
      json<AlarmPage>('GET', `/alarms${alarmQueryString(filter, cursor)}`, undefined, signal),
    summary: (signal?: AbortSignal) => json<AlarmSummary>('GET', '/alarms/summary', undefined, signal),
    get: (id: string, signal?: AbortSignal) => json<AlarmDetail>('GET', `/alarms/${seg(id)}`, undefined, signal),
    markSeen: async () => void (await client.send('POST', '/alarms/seen', {})),
    acknowledge: (id: string, comment?: string | null) => json<AlarmDetail>('POST', `/alarms/${seg(id)}/ack`, comment ? { comment } : {}),
    shelve: (id: string, minutes: number, comment?: string | null) =>
      json<AlarmDetail>('POST', `/alarms/${seg(id)}/shelve`, comment ? { minutes, comment } : { minutes }),
    unshelve: (id: string, comment?: string | null) => json<AlarmDetail>('POST', `/alarms/${seg(id)}/unshelve`, comment ? { comment } : {}),
    comment: (id: string, comment: string) => json<AlarmDetail>('POST', `/alarms/${seg(id)}/comment`, { comment }),
  }
}

export type AlarmsApi = ReturnType<typeof alarmsApi>

/** The time window of the trend chart around an alarm: from 1 h before the raise to 1 h after the clear (or now). */
export const alarmWindow = (alarm: Pick<Alarm, 'raisedAt' | 'clearedAt'>, now: number = Date.now()): { preset: null; from: number; to: number } => {
  const hour = 3_600_000
  const from = Date.parse(alarm.raisedAt) - hour
  const end = alarm.clearedAt ? Date.parse(alarm.clearedAt) + hour : now
  return { preset: null, from: Math.floor(from / 60_000) * 60_000, to: Math.ceil(Math.min(Math.max(end, from + 2 * hour), now) / 60_000) * 60_000 }
}
