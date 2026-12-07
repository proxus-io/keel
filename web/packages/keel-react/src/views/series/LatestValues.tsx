import { Text, Tooltip } from '@mantine/core'
import { keepPreviousData, useQueries } from '@tanstack/react-query'
import { createContext, use, useEffect, useState, useSyncExternalStore, type ReactNode } from 'react'
import { fetchLatestSeries, type LatestValue, type SeriesMeta } from '../../api/seriesTypes'
import type { EntityMeta } from '../../api/types'
import { useKeel } from '../../context'
import { formatDateTime } from '../../format'
import { t } from '../../i18n/i18n'
import { useUiSettings } from '../../settings/SettingsProvider'
import { seriesKeys } from './seriesHooks'
import { chunkIds, createLatestHub, latestByObject, latestCellState, MAX_LATEST_SERIES, type LatestHub } from './latestColumns'
import { formatSeriesValue } from './seriesModel'

interface LatestValuesContextValue {
  hub: LatestHub
  values: ReadonlyMap<string, Record<string, LatestValue | null>>
  /** Ids requested but not answered yet (not registered yet, or their chunk is still loading without an earlier answer). */
  pending: (id: string) => boolean
  /** When the oldest answer was read (ms): the reference time of the staleness check (never `Date.now()` during render). */
  readAt: number
  staleMs: number
}

const LatestValuesContext = createContext<LatestValuesContextValue | null>(null)

/**
 * Feeds the latest-value columns of one list (`[TimeSeries]` columns): the cells rendered right now register their row id and series,
 * and the provider reads them with one `POST /api/series/latest` per 200 ids (a grid window is far below that), within 24 h, refreshed
 * every `telemetry.livePollSeconds` (telemetry ingest publishes no live events, so the cells poll like live trend charts). The server
 * answers only readable objects and series, under the caller's tenant; anything else stays an empty cell.
 */
export function LatestValuesProvider({ entity, children }: { entity: EntityMeta; children: ReactNode }) {
  const { client } = useKeel()
  const ui = useUiSettings()
  const [hub] = useState(createLatestHub)
  const wanted = useSyncExternalStore(hub.subscribe, hub.snapshot, hub.snapshot)
  const entityId = entity.id
  const series = wanted.series.slice(0, MAX_LATEST_SERIES)
  const chunks = chunkIds(wanted.ids)
  const results = useQueries({
    queries: chunks.map((ids) => ({
      queryKey: [...seriesKeys.latest(entityId, ids, series), '24h', 'column'] as const,
      queryFn: ({ signal }: { signal: AbortSignal }) => fetchLatestSeries(client, { entity: entityId, ids, series, within: '24h' }, signal),
      enabled: series.length > 0,
      placeholderData: keepPreviousData,
      refetchInterval: ui.trendLivePoll * 1000,
      staleTime: 5_000,
    })),
  })
  const requested = new Set(wanted.ids)
  const waiting = new Set<string>()
  results.forEach((r, i) => {
    if ((r.data === undefined && !r.isError) || r.isPlaceholderData) for (const id of chunks[i] ?? []) waiting.add(id)
  })
  const values = latestByObject(results.map((r) => r.data))
  const readAt = results.reduce((min, r) => (r.dataUpdatedAt > 0 ? Math.min(min, r.dataUpdatedAt) : min), Number.POSITIVE_INFINITY)
  const value: LatestValuesContextValue = {
    hub,
    values,
    // A previous answer for the id is kept while its new chunk loads (no flicker when the window scrolls).
    pending: (id) => !requested.has(id) || (waiting.has(id) && !values.has(id)),
    readAt: Number.isFinite(readAt) ? readAt : 0,
    staleMs: ui.seriesStale * 1000,
  }
  return <LatestValuesContext value={value}>{children}</LatestValuesContext>
}

/**
 * A latest-value cell: the value with its unit and a small status dot; the tooltip gives the reading time; a value older than
 * `telemetry.staleSeconds` is dimmed. No reading in 24 h (or an object the caller cannot read) is a dash. Outside a
 * {@link LatestValuesProvider} it renders nothing.
 */
export function SeriesCell({ series, id }: { series: SeriesMeta; id: string | null }) {
  const ctx = use(LatestValuesContext)
  const hub = ctx?.hub
  const name = series.name
  useEffect(() => (hub && id ? hub.register(id, name) : undefined), [hub, id, name])
  if (!ctx || !id) return null
  const state = latestCellState(ctx.values.get(id), name, !ctx.pending(id), ctx.readAt, ctx.staleMs)
  if (state.kind === 'loading') return <Text span fz="xs" c="dimmed" aria-busy="true" data-testid="keel-series-cell" data-state="loading">…</Text>
  if (state.kind === 'none') {
    return (
      <Text span c="dimmed" title={t('series.cellNone')} data-testid="keel-series-cell" data-state="none">
        —
      </Text>
    )
  }
  const label = t(state.stale ? 'series.cellStale' : 'series.cellAt', { time: formatDateTime(state.time) })
  return (
    <Tooltip label={label} withinPortal openDelay={300}>
      <span className="keel-series-cell" data-testid="keel-series-cell" data-state={state.stale ? 'stale' : 'fresh'}
        data-series={name} aria-label={`${formatSeriesValue(state.value, series.unit)}, ${label}`}>
        <span className="keel-series-cell-dot" aria-hidden />
        {formatSeriesValue(state.value, series.unit)}
      </span>
    </Tooltip>
  )
}
