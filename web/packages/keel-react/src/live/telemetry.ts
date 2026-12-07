// Interest-based telemetry streaming over the shared /api/events SSE connection (server: src/Keel.AspNetCore/Live/TelemetrySubscriptions.cs).
// subscribeTelemetry registers one subscription (PUT /api/live/subscriptions with the connection's full set, debounced) and calls the
// handler with coalesced frames; the returned function unsubscribes. Data stays out of React state (append to ring buffers).
// LiveUpdates attaches the stream: the `hello` connection id, `telemetry` / `gap` events, server resets and reconnects.

import { useEffect, useRef } from 'react'
import type { KeelClient } from '../api/client'
import type { LiveSubscription } from '../dashboards/model/wire'

export interface TelemetryFrame {
  type: 'telemetry'
  key: string
  seq: number
  /** Epoch ms. */
  t: number[]
  /** Per field; window mode adds `${field}.min` / `${field}.max`. With splitBy, fields are `${field}|${seriesKey}`. */
  values: Record<string, (number | null)[]>
}

export interface TelemetryGap {
  type: 'gap'
  key: string
  /** Epoch ms from which the client should backfill from history. */
  from: number
}

export type TelemetryEvent = TelemetryFrame | TelemetryGap

/** Extra callbacks of {@link subscribeTelemetry}: the server rejected the subscription (or there is no live stream), or accepted it. */
export interface TelemetrySubscribeOptions {
  /** The subscription will not deliver: a server reason, or `unavailable` (no stream, live disabled, connection lost on another node). */
  onRejected?: (reason: string) => void
  onAccepted?: () => void
}

/** Debounce of subscription changes before the set is PUT. */
export const TELEMETRY_PUT_DEBOUNCE_MS = 100
export const TELEMETRY_UNAVAILABLE = 'unavailable'

interface Entry {
  subscription: LiveSubscription
  handlers: Set<(event: TelemetryEvent) => void>
  options: Set<TelemetrySubscribeOptions>
  /** Newest frame time received (epoch ms); the gap start after a reconnect. */
  last: number
  state: 'pending' | 'accepted' | 'rejected'
  reason?: string
}

const isNumberArray = (v: unknown): v is (number | null)[] => Array.isArray(v) && v.every((x) => x === null || typeof x === 'number')

/** Validates a `telemetry` payload (untrusted input); null when malformed. */
export const parseTelemetryFrame = (data: string): TelemetryFrame | null => {
  try {
    const v = JSON.parse(data) as Record<string, unknown>
    if (typeof v.key !== 'string' || typeof v.seq !== 'number' || !isNumberArray(v.t) || v.t.some((x) => x === null)) return null
    if (typeof v.values !== 'object' || v.values === null || Array.isArray(v.values)) return null
    const values = v.values as Record<string, unknown>
    if (!Object.values(values).every(isNumberArray)) return null
    return { type: 'telemetry', key: v.key, seq: v.seq, t: v.t as number[], values: values as TelemetryFrame['values'] }
  } catch {
    return null
  }
}

/** Validates a `gap` payload; null when malformed. */
export const parseTelemetryGap = (data: string): TelemetryGap | null => {
  try {
    const v = JSON.parse(data) as Record<string, unknown>
    return typeof v.key === 'string' && typeof v.from === 'number' ? { type: 'gap', key: v.key, from: v.from } : null
  } catch {
    return null
  }
}

/**
 * The union of this page's telemetry subscriptions on one event stream. Keys are client-chosen; subscribers of the same key share it.
 * The set is PUT (debounced) on every change and after every new connection (`hello`); a new connection, a server `reset` and a
 * stream that went away emit a `gap` per subscription (from its last received time) so widgets backfill from history.
 */
export class TelemetryStreams {
  private client: KeelClient | null = null
  private connection: string | null = null
  private readonly entries = new Map<string, Entry>()
  private timer: ReturnType<typeof setTimeout> | undefined
  private generation = 0
  private inFlight = false
  private again = false
  private connected = false

  constructor(private readonly now: () => number = Date.now, private readonly debounceMs = TELEMETRY_PUT_DEBOUNCE_MS) {}

  /** Uses `client` for PUTs (LiveUpdates while a stream is wanted); null detaches (subscribers are told the stream is unavailable). */
  attach(client: KeelClient | null): void {
    this.client = client
    if (!client) this.setConnection(null)
  }

  /**
   * The `hello` of a (new) stream, or null when it ended (subscribers hear `unavailable` meanwhile). Every connection after the first
   * emits a gap per subscription (values were missed while disconnected) and re-sends the set.
   */
  setConnection(id: string | null): void {
    if (id === this.connection) return
    this.connection = id
    if (id === null) {
      for (const entry of this.entries.values()) this.reject(entry, TELEMETRY_UNAVAILABLE)
      return
    }
    if (this.connected) this.gapAll()
    this.connected = true
    for (const entry of this.entries.values()) entry.state = 'pending'
    this.schedule()
  }

  /** The server reset the stream (queue overflow, lost notifications): every subscription backfills. */
  reset(): void {
    this.gapAll()
  }

  /** A `telemetry` or `gap` event of the stream. */
  dispatch(event: TelemetryEvent): void {
    const entry = this.entries.get(event.key)
    if (!entry) return
    if (event.type === 'telemetry') for (const t of event.t) if (t > entry.last) entry.last = t
    for (const handler of [...entry.handlers]) handler(event)
  }

  subscribe(subscription: LiveSubscription, handler: (event: TelemetryEvent) => void, options: TelemetrySubscribeOptions = {}): () => void {
    let entry = this.entries.get(subscription.key)
    if (!entry) {
      entry = { subscription, handlers: new Set(), options: new Set(), last: this.now(), state: 'pending' }
      this.entries.set(subscription.key, entry)
      this.schedule()
    } else if (entry.state === 'rejected') queueMicrotask(() => options.onRejected?.(entry!.reason ?? TELEMETRY_UNAVAILABLE))
    else if (entry.state === 'accepted') queueMicrotask(() => options.onAccepted?.())
    entry.handlers.add(handler)
    entry.options.add(options)
    const current = entry
    return () => {
      current.handlers.delete(handler)
      current.options.delete(options)
      if (current.handlers.size === 0 && this.entries.get(subscription.key) === current) {
        this.entries.delete(subscription.key)
        this.schedule()
      }
    }
  }

  /** The keys currently subscribed (tests, diagnostics). */
  get keys(): string[] {
    return [...this.entries.keys()]
  }

  private gapAll(): void {
    for (const [key, entry] of this.entries) {
      const gap: TelemetryGap = { type: 'gap', key, from: entry.last }
      for (const handler of [...entry.handlers]) handler(gap)
    }
  }

  private reject(entry: Entry, reason: string): void {
    entry.state = 'rejected'
    entry.reason = reason
    for (const o of entry.options) o.onRejected?.(reason)
  }

  private schedule(): void {
    if (this.timer !== undefined) return
    this.timer = setTimeout(() => {
      this.timer = undefined
      void this.put()
    }, this.debounceMs)
  }

  private async put(): Promise<void> {
    if (!this.client || this.connection === null) return
    if (this.inFlight) {
      this.again = true
      return
    }
    this.inFlight = true
    const generation = ++this.generation
    const connection = this.connection
    const sent = [...this.entries.values()]
    try {
      const response = await this.client.send('PUT', '/live/subscriptions', { connection, items: sent.map((e) => e.subscription) })
      const body = (await response.json()) as { accepted?: string[]; rejected?: { key: string; reason: string }[] }
      if (generation !== this.generation || connection !== this.connection) return
      const accepted = new Set(body.accepted ?? [])
      const reasons = new Map((body.rejected ?? []).map((r) => [r.key, r.reason]))
      for (const entry of sent) {
        if (this.entries.get(entry.subscription.key) !== entry) continue
        if (accepted.has(entry.subscription.key)) {
          if (entry.state !== 'accepted') for (const o of entry.options) o.onAccepted?.()
          entry.state = 'accepted'
        } else this.reject(entry, reasons.get(entry.subscription.key) ?? TELEMETRY_UNAVAILABLE)
      }
    } catch {
      // 404: the connection lives on another node (or just ended); the next hello re-sends the set.
      if (generation === this.generation) for (const entry of sent) if (this.entries.get(entry.subscription.key) === entry) this.reject(entry, TELEMETRY_UNAVAILABLE)
    } finally {
      this.inFlight = false
      if (this.again) {
        this.again = false
        this.schedule()
      }
    }
  }
}

/** The page's telemetry streams (attached by LiveUpdates). */
export const telemetryStreams = new TelemetryStreams()

/**
 * Subscribes to live telemetry on the page's event stream; the handler gets coalesced frames and gaps (backfill from history). Returns
 * the unsubscribe function. `options.onRejected` tells when values will not come (server reason or `unavailable`: fall back to polling).
 */
export function subscribeTelemetry(subscription: LiveSubscription, handler: (event: TelemetryEvent) => void,
  options?: TelemetrySubscribeOptions): () => void {
  return telemetryStreams.subscribe(subscription, handler, options)
}

/**
 * React binding of {@link subscribeTelemetry}: subscribes while mounted and `subscription` is set (re-subscribes when its JSON changes);
 * the latest `handler` is always called (no React state is involved: write to refs / ring buffers).
 */
export function useTelemetryStream(subscription: LiveSubscription | null, handler: (event: TelemetryEvent) => void,
  options?: TelemetrySubscribeOptions): void {
  const handlerRef = useRef(handler)
  const optionsRef = useRef(options)
  handlerRef.current = handler
  optionsRef.current = options
  const json = subscription ? JSON.stringify(subscription) : null
  useEffect(() => {
    if (json === null) return
    return subscribeTelemetry(JSON.parse(json) as LiveSubscription, (e) => handlerRef.current(e), {
      onRejected: (reason) => optionsRef.current?.onRejected?.(reason),
      onAccepted: () => optionsRef.current?.onAccepted?.(),
    })
  }, [json])
}
