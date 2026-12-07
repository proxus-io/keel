import { useQueries, useQuery } from '@tanstack/react-query'
import { boundSeries, fetchLatestSeries, fetchObjectSeries, type SeriesMeta } from '../../api/seriesTypes'
import type { SeriesRequest } from '../../api/trendTypes'
import type { EntityMeta } from '../../api/types'
import { useKeel } from '../../context'
import { currentTimeZone } from '../../i18n/i18n'
import type { SeriesSource } from '../trend/useSeries'
import { browserTimeZone, presetWindow } from '../trend/trendModel'

/** At most this many series per request (the server's `SeriesRequest.MaxSeries`). */
const MAX_SERIES = 12

/** Query keys (under the entity's keys, so invalidating the entity refreshes them). */
export const seriesKeys = {
  object: (entityId: string, id: string) => ['keel', 'entity', entityId, 'objectSeries', id] as const,
  latest: (entityId: string, ids: readonly string[], series: readonly string[]) =>
    ['keel', 'entity', entityId, 'latestSeries', [...ids].sort(), series] as const,
}

/** The trend views' series source for one object: `POST /api/data/{entity}/{id}/series/query` (no split, no filter). */
export const useObjectSeriesSource = (entityId: string, id: string): SeriesSource => {
  const { client } = useKeel()
  return {
    key: seriesKeys.object(entityId, id),
    run: ({ from, to, bucket, points, series, timeZone }: SeriesRequest, signal?: AbortSignal) =>
      fetchObjectSeries(client, entityId, id, { from, to, bucket, points, series, timeZone }, signal),
  }
}

/** Sparklines of an object's series: each in its default aggregation over `preset`, about `points` buckets. */
export const useSeriesOverview = (entity: EntityMeta, id: string, series: readonly SeriesMeta[], preset = '24h', points = 48) => {
  const { client } = useKeel()
  const window = presetWindow(preset)
  const specs = series.slice(0, MAX_SERIES).map((s) => ({ field: s.name, fn: s.aggregate }))
  return useQuery({
    queryKey: [...seriesKeys.object(entity.id, id), 'overview', preset, points, specs, window.to] as const,
    queryFn: ({ signal }) => fetchObjectSeries(client, entity.id, id, {
      from: new Date(window.from).toISOString(), to: new Date(window.to).toISOString(), bucket: 'auto', points, series: specs,
      timeZone: currentTimeZone() ?? browserTimeZone(),
    }, signal),
    enabled: specs.length > 0,
  })
}

/**
 * The newest reading per object of the entity's bound series (`POST /api/series/latest`, within 24 h). Unreadable objects are absent
 * from the answer, so their badges and cells stay empty; nothing is requested when the entity has no series the caller may read.
 */
export const useLatestSeries = (entity: EntityMeta | undefined, ids: readonly string[], within: '1h' | '24h' | '7d' = '24h') => {
  const { client } = useKeel()
  const names = boundSeries(entity?.series).slice(0, MAX_SERIES).map((s) => s.name)
  const unique = [...new Set(ids)].slice(0, 200)
  const entityId = entity?.id ?? ''
  return useQuery({
    queryKey: [...seriesKeys.latest(entityId, unique, names), within] as const,
    queryFn: ({ signal }) => fetchLatestSeries(client, { entity: entityId, ids: unique, series: names, within }, signal),
    enabled: entityId !== '' && names.length > 0 && unique.length > 0,
    staleTime: 15_000,
  })
}

/** The first bound series with a reading, per object: the latest-value badge of a graph node or a list row. */
export interface LatestBadge {
  series: SeriesMeta
  value: number | null
  time: string
}

/**
 * Latest-value badges for the objects of a graph (one `/series/latest` call per entity with bound series, at most 200 ids each);
 * objects of entities without readable series, and objects the caller cannot read, get none.
 */
export const useLatestBadges = (objects: readonly { entity: string; id: string }[], lookup: (entityId: string) => EntityMeta | undefined) => {
  const { client } = useKeel()
  const groups = new Map<string, string[]>()
  for (const o of objects) {
    const series = boundSeries(lookup(o.entity)?.series)
    if (series.length === 0) continue
    const ids = groups.get(o.entity) ?? []
    if (ids.length < 200) ids.push(o.id)
    groups.set(o.entity, ids)
  }
  const results = useQueries({
    queries: [...groups].map(([entityId, ids]) => {
      const names = boundSeries(lookup(entityId)?.series).slice(0, MAX_SERIES).map((s) => s.name)
      return {
        queryKey: [...seriesKeys.latest(entityId, ids, names), '24h'] as const,
        queryFn: ({ signal }: { signal: AbortSignal }) => fetchLatestSeries(client, { entity: entityId, ids, series: names, within: '24h' }, signal),
        staleTime: 15_000,
      }
    }),
  })
  const badges = new Map<string, LatestBadge>()
  const entities = [...groups.keys()]
  entities.forEach((entityId, i) => {
    const series = boundSeries(lookup(entityId)?.series)
    for (const item of results[i]?.data?.items ?? []) {
      const s = series.find((x) => item.values[x.name])
      const v = s ? item.values[s.name] : null
      if (s && v) badges.set(item.id, { series: s, value: v.value, time: v.time })
    }
  })
  return badges
}
