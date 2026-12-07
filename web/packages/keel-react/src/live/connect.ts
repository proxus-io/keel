import { KeelApiError, type KeelClient } from '../api/client'
import { parseSse } from '../api/sse'
import { parseLiveAlarm, type LiveAlarm } from '../alarms/alarmModel'
import { parseTelemetryFrame, parseTelemetryGap, type TelemetryEvent } from './telemetry'

/** A change notification (GET /api/events): never values; `ids: null` = entity-wide (refetch everything of the entity). */
export interface LiveChange {
  entity: string
  op: 'create' | 'update' | 'delete'
  ids: string[] | null
  /** Row versions parallel to `ids` (the same strings as `$version`); null for deletes and entity-wide changes. */
  versions: string[] | null
  /** The signed-in user made the change (on any tab or device). */
  self: boolean
}

/** What the stream tells the cache: one change, or "refetch everything" (overflow, lost events, reconnect). */
export type LiveEvent = { type: 'change'; change: LiveChange } | { type: 'reset'; reason: string }

/** `off`: the server has no stream (or the caller stopped it); `offline`: waiting to reconnect. */
export type LiveStatus = 'off' | 'connecting' | 'connected' | 'offline'

export interface ConnectLiveOptions {
  onEvent: (event: LiveEvent) => void
  onStatus?: (status: LiveStatus) => void
  /** `event: alarm` (alarm transitions; no values): the alarm queries refetch, critical raises may pop up a toast. */
  onAlarm?: (alarm: LiveAlarm) => void
  /** `event: hello` of every (re)connection: its connection id names the stream in PUT /api/live/subscriptions. */
  onHello?: (connection: string | null) => void
  /** `event: telemetry` / `event: gap` (live telemetry, see live/telemetry.ts). */
  onTelemetry?: (event: TelemetryEvent) => void
  signal: AbortSignal
  /** Test seams. */
  random?: () => number
  sleep?: (ms: number, signal: AbortSignal) => Promise<void>
}

/** Reconnect delay: 1 s doubling up to 30 s, ± 20 % jitter (`attempt` 0 = first retry). */
export const backoffDelay = (attempt: number, random: () => number = Math.random): number =>
  Math.round(Math.min(30_000, 1000 * 2 ** Math.max(0, attempt)) * (0.8 + random() * 0.4))

const defaultSleep = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    const timer = setTimeout(done, ms)
    function done() {
      clearTimeout(timer)
      signal.removeEventListener('abort', done)
      resolve()
    }
    signal.addEventListener('abort', done, { once: true })
  })

const isId = (v: unknown): v is string => typeof v === 'string' && v.length > 0 && v.length <= 64

/** Validates a `change` payload (untrusted input); null when malformed. */
export const parseChange = (data: string): LiveChange | null => {
  try {
    const v = JSON.parse(data) as Record<string, unknown>
    if (typeof v.entity !== 'string' || !['create', 'update', 'delete'].includes(v.op as string) || typeof v.self !== 'boolean') return null
    const ids = v.ids === null ? null : Array.isArray(v.ids) && v.ids.every(isId) ? (v.ids as string[]) : undefined
    const versions = v.versions === null ? null : Array.isArray(v.versions) && v.versions.every(isId) ? (v.versions as string[]) : undefined
    if (ids === undefined || versions === undefined || (versions && (!ids || versions.length !== ids.length))) return null
    return { entity: v.entity, op: v.op as LiveChange['op'], ids, versions, self: v.self }
  } catch {
    return null
  }
}

/** The connection id of a `hello` payload (null when absent or malformed). */
export const parseHello = (data: string): string | null => {
  try {
    const v = JSON.parse(data) as Record<string, unknown>
    return typeof v.connection === 'string' && /^[0-9a-f]{1,64}$/.test(v.connection) ? v.connection : null
  } catch {
    return null
  }
}

/**
 * Keeps a change-notification stream open until `signal` aborts. A fetch-based reader (the bearer header is sent; no tokens in
 * URLs). Reconnects with backoff (1 → 30 s, jitter; 429 / 503 honour Retry-After), immediately with a fresh token on `reauth`, and
 * emits a synthetic `reset` after every reconnect (events may have been missed while disconnected). 401 and 404 stop it (the
 * client's onUnauthorized handles 401; 404 = the server has no stream).
 */
export async function connectLive(client: KeelClient, options: ConnectLiveOptions): Promise<void> {
  const { signal, onEvent } = options
  const status = (s: LiveStatus) => options.onStatus?.(s)
  const sleep = options.sleep ?? defaultSleep
  let attempt = 0
  let connectedBefore = false
  while (!signal.aborted) {
    status('connecting')
    let wait: number
    try {
      const response = await client.openEvents(signal)
      if (!response.body) throw new Error('The event stream has no body.')
      status('connected')
      if (connectedBefore) onEvent({ type: 'reset', reason: 'reconnect' })
      connectedBefore = true
      attempt = 0
      let reauth = false
      for await (const message of parseSse(response.body)) {
        if (message.event === 'telemetry' || message.event === 'gap') {
          const event = message.event === 'gap' ? parseTelemetryGap(message.data) : parseTelemetryFrame(message.data)
          if (event) options.onTelemetry?.(event)
        } else if (message.event === 'hello') {
          options.onHello?.(parseHello(message.data))
        } else if (message.event === 'change') {
          const change = parseChange(message.data)
          if (change) onEvent({ type: 'change', change })
        } else if (message.event === 'alarm') {
          const alarm = parseLiveAlarm(message.data)
          if (alarm) options.onAlarm?.(alarm)
        } else if (message.event === 'reset') {
          onEvent({ type: 'reset', reason: 'server' })
        } else if (message.event === 'reauth') {
          reauth = true
          break
        }
      }
      if (signal.aborted) break
      if (reauth) continue
      wait = backoffDelay(0, options.random) // the server ended the stream (shutdown): reconnect soon
    } catch (error) {
      if (signal.aborted) break
      if (error instanceof KeelApiError && (error.status === 401 || error.status === 403 || error.status === 404)) {
        status('off')
        return
      }
      wait = error instanceof KeelApiError && error.retryAfterSeconds
        ? error.retryAfterSeconds * 1000
        : backoffDelay(attempt, options.random)
      attempt++
    }
    options.onHello?.(null)
    status('offline')
    await sleep(wait, signal)
  }
  status('off')
}
