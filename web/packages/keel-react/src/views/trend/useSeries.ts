import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { useMeta } from '../../api/hooks'
import type { SeriesRequest, SeriesResult } from '../../api/trendTypes'
import { useKeel } from '../../context'
import type { LiveSubscription } from '../../dashboards/model/wire'
import { useTelemetryStream } from '../../live/telemetry'
import { presetWindow, type TrendWindow } from './trendModel'

/** The request without its range: the window supplies from/to. */
export type SeriesBase = Omit<SeriesRequest, 'from' | 'to'>

/** Another source of the same series shape (e.g. an object's time-series properties): its query key and request function. */
export interface SeriesSource {
  key: readonly unknown[]
  run: (request: SeriesRequest, signal?: AbortSignal) => Promise<SeriesResult>
}

/** While the live stream drives a chart, it refetches at most this often (ms), and polls this slowly as a safety net (s). */
export const LIVE_REFETCH_MS = 2000
export const LIVE_SAFETY_POLL_SECONDS = 120

/** The live telemetry subscription that tells a following trend of a telemetry entity that new readings arrived (null: none). */
export const trendLiveSubscription = (entityId: string, base: SeriesBase): LiveSubscription | null => {
  const fields = [...new Set(base.series.map((s) => s.field).filter((f) => f && f !== '*'))]
  if (fields.length === 0) return null
  return {
    key: `trend:${entityId}:${JSON.stringify([fields, base.splitBy ?? null, base.filter ?? null])}`,
    entity: entityId,
    fields,
    ...(base.splitBy ? { splitBy: base.splitBy } : {}),
    ...(base.filter ? { filter: base.filter } : {}),
    mode: 'last',
    maxHz: 1,
  }
}

/**
 * Trend series of a telemetry entity over `window`. In live mode (relative presets only) the window is re-anchored to now on every
 * fetch. When the server streams live telemetry for the chart (`meta.live.enabled`, a telemetry entity, the subscription accepted),
 * new readings trigger a refetch (at most every {@link LIVE_REFETCH_MS}; a `gap` refetches at once) and polling slows to a safety net;
 * otherwise the chart polls every `pollSeconds` (`telemetry.livePollSeconds`). Kept under the entity's query keys, so invalidating the
 * entity refreshes it.
 */
export const useSeries = (entityId: string, base: SeriesBase, window: TrendWindow, live: boolean, pollSeconds: number, enabled = true,
  source?: SeriesSource) => {
  const { client } = useKeel()
  const meta = useMeta()
  const preset = window.preset
  const following = live && preset !== null
  const prefix = source?.key ?? ['keel', 'entity', entityId, 'series']
  const [streaming, setStreaming] = useState(false)
  const query = useQuery({
    queryKey: following ? [...prefix, base, 'live', preset] : [...prefix, base, window.from, window.to],
    queryFn: ({ signal }) => {
      const w = following && preset !== null ? presetWindow(preset) : window
      const request = { ...base, from: new Date(w.from).toISOString(), to: new Date(w.to).toISOString() }
      return source ? source.run(request, signal) : client.series(entityId, request, signal)
    },
    placeholderData: keepPreviousData,
    refetchInterval: following ? Math.max(5, streaming ? LIVE_SAFETY_POLL_SECONDS : pollSeconds) * 1000 : false,
    refetchIntervalInBackground: false,
    enabled,
  })
  const canStream = following && enabled && !source && meta.data?.live?.enabled === true
  const subscription = canStream ? trendLiveSubscription(entityId, base) : null
  const refetch = useRef(query.refetch)
  refetch.current = query.refetch
  const last = useRef(0)
  const pending = useRef<ReturnType<typeof setTimeout> | undefined>(undefined)
  useEffect(() => () => clearTimeout(pending.current), [])
  const subscribed = subscription !== null
  useEffect(() => {
    if (!subscribed) setStreaming(false)
  }, [subscribed])
  useTelemetryStream(subscription, (event) => {
    if (event.type === 'gap') {
      last.current = Date.now()
      void refetch.current()
      return
    }
    if (pending.current !== undefined) return
    const wait = Math.max(0, last.current + LIVE_REFETCH_MS - Date.now())
    pending.current = setTimeout(() => {
      pending.current = undefined
      last.current = Date.now()
      void refetch.current()
    }, wait)
  }, { onAccepted: () => setStreaming(true), onRejected: () => setStreaming(false) })
  return query
}
