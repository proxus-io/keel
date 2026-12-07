import { keepPreviousData, useQuery } from '@tanstack/react-query'
import type { SeriesRequest, SeriesResult } from '../../api/trendTypes'
import { useKeel } from '../../context'
import { presetWindow, type TrendWindow } from './trendModel'

/** The request without its range: the window supplies from/to. */
export type SeriesBase = Omit<SeriesRequest, 'from' | 'to'>

/** Another source of the same series shape (e.g. an object's time-series properties): its query key and request function. */
export interface SeriesSource {
  key: readonly unknown[]
  run: (request: SeriesRequest, signal?: AbortSignal) => Promise<SeriesResult>
}

/**
 * Trend series of a telemetry entity over `window`. In live mode (relative presets only) the window is re-anchored to now on every
 * fetch and refetched every `pollSeconds`: telemetry ingest publishes no live events, so the chart polls (`telemetry.livePollSeconds`).
 * Kept under the entity's query keys, so invalidating the entity refreshes it.
 */
export const useSeries = (entityId: string, base: SeriesBase, window: TrendWindow, live: boolean, pollSeconds: number, enabled = true,
  source?: SeriesSource) => {
  const { client } = useKeel()
  const preset = window.preset
  const following = live && preset !== null
  const prefix = source?.key ?? ['keel', 'entity', entityId, 'series']
  return useQuery({
    queryKey: following ? [...prefix, base, 'live', preset] : [...prefix, base, window.from, window.to],
    queryFn: ({ signal }) => {
      const w = following && preset !== null ? presetWindow(preset) : window
      const request = { ...base, from: new Date(w.from).toISOString(), to: new Date(w.to).toISOString() }
      return source ? source.run(request, signal) : client.series(entityId, request, signal)
    },
    placeholderData: keepPreviousData,
    refetchInterval: following ? Math.max(5, pollSeconds) * 1000 : false,
    refetchIntervalInBackground: false,
    enabled,
  })
}
