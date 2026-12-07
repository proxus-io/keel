import type { KeelClient } from './client'
import type { SeriesRequest, SeriesResult, TrendAggregate } from './trendTypes'

/** How a series is drawn between readings (`[TimeSeries(Interpolation = ..)]`). */
export type SeriesInterpolation = 'linear' | 'step' | 'none'

/** A time-series property of an entity (`[TimeSeries]` / `[TimeSeriesRollup]`), trimmed for the caller in /api/meta. */
export interface SeriesMeta {
  name: string
  caption: string
  unit: string | null
  quantity?: { kind?: string; unitIri?: string; ucum?: string }
  interpolation: SeriesInterpolation
  aggregate: TrendAggregate
  /** Initial range preset (15m, 1h, 24h, 7d, 30d). */
  defaultRange: string
  /** Source telemetry entity of a bound series. */
  source?: string
  /** A derived series: `series` of the objects related through `relation` (entity `entityId`), aggregated per bucket. */
  rollup?: { relation: string; entityId: string; series: string }
  semantic?: unknown
}

/** Body of `POST /api/data/{entity}/{id}/series/query`: a series request whose fields are series names (no split, no filter). */
export type ObjectSeriesRequest = Omit<SeriesRequest, 'splitBy' | 'top' | 'filter'>

/** The answer: the telemetry series shape, plus one entry per rollup (related objects read, fan-out limit reached). */
export interface ObjectSeriesResult extends SeriesResult {
  rollups?: { relation: string; objects: number; truncated: boolean }[]
}

/** Body of `POST /api/series/latest`. */
export interface LatestSeriesRequest {
  entity: string
  /** At most 200. */
  ids: string[]
  /** Default: every readable bound series (rollups are not supported here). */
  series?: string[]
  within?: '15m' | '1h' | '24h' | '7d' | '30d'
}

export interface LatestValue {
  value: number | null
  /** ISO time of the reading. */
  time: string
}

/** Readable objects only (hidden and missing ids are absent); a series without a reading in the window is `null`. */
export interface LatestSeriesResult {
  items: { id: string; values: Record<string, LatestValue | null> }[]
}

/** Bucketed series of one object (object, series and source telemetry permissions apply; unknown and denied series are the same 400). */
export const fetchObjectSeries = async (client: KeelClient, entityId: string, id: string, request: ObjectSeriesRequest,
  signal?: AbortSignal): Promise<ObjectSeriesResult> => {
  const response = await client.send('POST', `/data/${encodeURIComponent(entityId)}/${encodeURIComponent(id)}/series/query`, request, signal)
  return (await response.json()) as ObjectSeriesResult
}

/** The newest reading per object and series. */
export const fetchLatestSeries = async (client: KeelClient, request: LatestSeriesRequest, signal?: AbortSignal): Promise<LatestSeriesResult> => {
  const response = await client.send('POST', '/series/latest', request, signal)
  return (await response.json()) as LatestSeriesResult
}

/** The bound (non-rollup) series of an entity: the ones `/api/series/latest` answers. */
export const boundSeries = (series: readonly SeriesMeta[] | undefined): SeriesMeta[] => (series ?? []).filter((s) => !s.rollup)
