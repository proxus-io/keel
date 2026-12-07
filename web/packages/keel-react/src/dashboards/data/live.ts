// Live streaming of widget queries: subscriptions per live query (subscribeTelemetry), frames into ring buffers outside React
// state, redraws through the shared animation-frame scheduler, history refetch on `gap` and when a paused widget becomes visible.

import { useEffect, useState, useSyncExternalStore } from 'react'
import { subscribeTelemetry, type TelemetryEvent } from '../../live/telemetry'
import type { DashCriteria, DashboardWidget, WidgetQuery } from '../model/doc'
import { ALL_VARIABLE_VALUE, type DataFrame, type LiveSubscription, type QueryResult } from '../model/wire'
import { cancelFrame, scheduleFrame } from './frameScheduler'
import { LiveBuffer, liveKeyOf, mergeLive } from './liveBuffer'

/** Live points of one widget: buffers per query ref, a version bumped (once per animation frame) when points arrive. */
export class LiveFeed {
  readonly buffers = new Map<string, LiveBuffer>()
  private listeners = new Set<() => void>()
  private v = 0
  /** When points last arrived (epoch ms; 0 = none yet). */
  lastAt = 0
  readonly notify = () => {
    this.v++
    this.lastAt = Date.now()
    for (const l of this.listeners) l()
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  version = (): number => this.v

  buffer(ref: string): LiveBuffer {
    let b = this.buffers.get(ref)
    if (!b) {
      b = new LiveBuffer()
      this.buffers.set(ref, b)
    }
    return b
  }

  /** Applies one stream event to the buffer of `ref`; true when the widget must refetch its history (gap). */
  apply(ref: string, event: TelemetryEvent): boolean {
    if (event.type === 'gap') return true
    if (this.buffer(ref).append(event.t, event.values, event.seq) > 0) scheduleFrame(this.notify)
    return false
  }

  dispose(): void {
    cancelFrame(this.notify)
    this.listeners.clear()
  }
}

type LiveQuery = Extract<WidgetQuery, { live?: unknown }>

const isLive = (q: WidgetQuery): q is LiveQuery & { live: NonNullable<LiveQuery['live']> } => 'live' in q && !!q.live

/** Replaces `{field, op, param}` nodes with `in` over the variable's values (the server re-checks; this only scopes the stream). */
export const substituteParams = (criteria: DashCriteria | undefined, variables: Record<string, string[]>): unknown => {
  if (!criteria) return undefined
  if ('and' in criteria) return { and: criteria.and.map((c) => substituteParams(c, variables)) }
  if ('or' in criteria) return { or: criteria.or.map((c) => substituteParams(c, variables)) }
  if ('not' in criteria) return { not: substituteParams(criteria.not, variables) }
  if ('param' in criteria && typeof criteria.param === 'string') {
    const values = variables[criteria.param] ?? []
    return values.includes(ALL_VARIABLE_VALUE) ? { const: true } : { field: criteria.field, op: 'in', values }
  }
  return criteria
}

const idsOf = (ids: string | string[] | { param: string }, variables: Record<string, string[]>): string[] =>
  typeof ids === 'string' ? [ids] : Array.isArray(ids) ? ids : (variables[ids.param] ?? [])

/** The stream subscription of a live query (key: the frame's live key, else `${widget}:${ref}`). */
export const liveSubscriptionOf = (widgetId: string, query: WidgetQuery, frame: DataFrame | undefined, variables: Record<string, string[]>): LiveSubscription | null => {
  if (!isLive(query)) return null
  const key = frame?.live ?? `${widgetId}:${query.ref}`
  const base = { key, mode: query.live.mode, ...(query.live.maxHz ? { maxHz: query.live.maxHz } : {}) }
  switch (query.source) {
    case 'telemetry':
      return { ...base, entity: query.entity, filter: substituteParams(query.filter, variables), fields: query.series.map((s) => s.field), ...(query.splitBy ? { splitBy: query.splitBy } : {}) }
    case 'objectSeries':
      return { ...base, entity: query.entity, ids: idsOf(query.id, variables), fields: query.series.map((s) => s.field) }
    case 'latest':
      return { ...base, entity: query.entity, ids: idsOf(query.ids, variables), ...(query.series ? { fields: query.series } : {}) }
    default:
      return null
  }
}

/**
 * Streams the widget's live queries while `active` (visible, not editing). `onGap` refetches the history (gap events, and when a
 * paused widget resumes). Returns the feed, or null when the widget has no live query.
 */
export const useWidgetLive = (
  widgetId: string,
  widget: DashboardWidget,
  results: readonly QueryResult[] | undefined,
  variables: Record<string, string[]>,
  active: boolean,
  onGap: () => void,
): LiveFeed | null => {
  const [feed] = useState(() => new LiveFeed())
  const live = (widget.queries ?? []).filter(isLive)
  const frames = new Map((results ?? []).flatMap((r) => (r.status === 'ok' ? [[r.ref, r.frame] as const] : [])))
  const subs = live.flatMap((q) => {
    if (!frames.has(q.ref)) return []
    const s = liveSubscriptionOf(widgetId, q, frames.get(q.ref), variables)
    return s ? [{ ref: q.ref, sub: s }] : []
  })
  const signature = active ? JSON.stringify(subs) : ''
  useEffect(() => {
    if (!signature) return
    const parsed = JSON.parse(signature) as { ref: string; sub: LiveSubscription }[]
    let gapTimer: ReturnType<typeof setTimeout> | null = null
    const gap = () => {
      gapTimer ??= setTimeout(() => {
        gapTimer = null
        onGap()
      }, 250)
    }
    const stops = parsed.map(({ ref, sub }) => subscribeTelemetry(sub, (event) => {
      if (feed.apply(ref, event)) gap()
    }))
    return () => {
      for (const stop of stops) stop()
      if (gapTimer) clearTimeout(gapTimer)
    }
    // onGap is a fresh closure each render; the subscription set is what matters.
  }, [signature, feed])
  useEffect(() => () => feed.dispose(), [feed])
  return live.length > 0 ? feed : null
}

/** Re-renders on live points (at most once per animation frame) and returns the version. */
export const useLiveVersion = (feed: LiveFeed | null): number =>
  useSyncExternalStore(feed?.subscribe ?? noopSubscribe, feed?.version ?? zero, zero)

const noopSubscribe = () => () => {}
const zero = () => 0

/** Latest-value frames (rows per object): newest live value per `member|objectId` replaces the row's value. */
const mergeLatestRows = (frame: DataFrame, buffer: LiveBuffer): DataFrame => {
  const tail = buffer.since(-Infinity)
  if (tail.t.length === 0) return frame
  const lastOf = (col: (number | null)[] | undefined) => {
    if (!col) return undefined
    for (let i = col.length - 1; i >= 0; i--) if (col[i] !== null) return col[i]
    return undefined
  }
  const idField = frame.fields.find((f) => f.type === 'id')
  return {
    ...frame,
    fields: frame.fields.map((f) => {
      if (f.type !== 'number') return f
      if (f.series) {
        const v = lastOf(tail.values.get(liveKeyOf(f, tail.values.keys()) ?? ''))
        return v === undefined ? f : { ...f, values: f.values.map(() => v) }
      }
      if (!idField) return f
      return { ...f, values: f.values.map((old, i) => lastOf(tail.values.get(`${f.member ?? f.name}|${String(idField.values[i])}`)) ?? old) }
    }),
  }
}

/** Results with the live points merged (time frames: appended, trimmed to `windowMs`; latest rows: newest value per object). */
export const mergeLiveResults = (
  results: QueryResult[] | undefined,
  feed: LiveFeed | null,
  windowMs: number | undefined,
  // The feed's version: a dependency for memoizing callers (the buffers mutate in place).
  _version: number,
): QueryResult[] | undefined => {
  if (!results || !feed || feed.buffers.size === 0) return results
  return results.map((r) => {
    const buffer = feed.buffers.get(r.ref)
    if (r.status !== 'ok' || !buffer || buffer.length === 0) return r
    const hasTime = r.frame.fields.some((f) => f.type === 'time')
    return { ...r, frame: hasTime ? mergeLive(r.frame, buffer, windowMs) : mergeLatestRows(r.frame, buffer) }
  })
}
