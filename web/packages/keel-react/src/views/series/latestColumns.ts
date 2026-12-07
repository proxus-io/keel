import type { LatestSeriesResult, LatestValue } from '../../api/seriesTypes'

/** Ids per `POST /api/series/latest` request (the server's `LatestSeriesQuery.MaxIds`). */
export const MAX_LATEST_IDS = 200
/** Series per request (the server's `SeriesRequest.MaxSeries`). */
export const MAX_LATEST_SERIES = 12

/** The objects and series the rendered latest-value cells of a list ask for (sorted, so equal sets compare equal). */
export interface LatestWanted {
  ids: string[]
  series: string[]
}

/**
 * Collects what the mounted latest-value cells need: each cell registers its (row id, series) while it is rendered and unregisters on
 * unmount, so a virtualized grid asks only for the rows in its window. Changes are coalesced (`delay` ms) into one snapshot, which
 * keeps its identity while the set is unchanged (scrolling back and forth does not refetch). Framework-free (`useSyncExternalStore`).
 */
export interface LatestHub {
  register: (id: string, series: string) => () => void
  subscribe: (listener: () => void) => () => void
  snapshot: () => LatestWanted
}

const SEP = '\u0000'
const EMPTY: LatestWanted = { ids: [], series: [] }
const sameList = (a: readonly string[], b: readonly string[]) => a.length === b.length && a.every((x, i) => x === b[i])

export const createLatestHub = (delay = 120): LatestHub => {
  const counts = new Map<string, number>()
  const listeners = new Set<() => void>()
  let snapshot = EMPTY
  let timer: ReturnType<typeof setTimeout> | undefined
  const flush = () => {
    timer = undefined
    const ids = new Set<string>()
    const series = new Set<string>()
    for (const key of counts.keys()) {
      const at = key.indexOf(SEP)
      ids.add(key.slice(0, at))
      series.add(key.slice(at + 1))
    }
    const next = { ids: [...ids].sort(), series: [...series].sort() }
    if (sameList(next.ids, snapshot.ids) && sameList(next.series, snapshot.series)) return
    snapshot = next
    for (const l of listeners) l()
  }
  const schedule = () => {
    if (timer === undefined) timer = setTimeout(flush, delay)
  }
  return {
    register: (id, series) => {
      const key = id + SEP + series
      counts.set(key, (counts.get(key) ?? 0) + 1)
      schedule()
      let done = false
      return () => {
        if (done) return
        done = true
        const left = (counts.get(key) ?? 1) - 1
        if (left <= 0) counts.delete(key)
        else counts.set(key, left)
        schedule()
      }
    },
    subscribe: (listener) => {
      listeners.add(listener)
      return () => listeners.delete(listener)
    },
    snapshot: () => snapshot,
  }
}

/** Splits ids into request-sized chunks (at most `size` each). */
export const chunkIds = (ids: readonly string[], size = MAX_LATEST_IDS): string[][] => {
  const chunks: string[][] = []
  for (let i = 0; i < ids.length; i += size) chunks.push(ids.slice(i, i + size))
  return chunks
}

/** Latest values by object id from the answers (unreadable and missing objects are absent from them, so their cells stay empty). */
export const latestByObject = (results: readonly (LatestSeriesResult | undefined)[]): Map<string, Record<string, LatestValue | null>> => {
  const map = new Map<string, Record<string, LatestValue | null>>()
  for (const r of results) for (const item of r?.items ?? []) map.set(item.id, item.values)
  return map
}

/** What one latest-value cell shows. */
export type LatestCellState =
  | { kind: 'loading' }
  /** No reading within the window, or the object is not readable (absent from the answer): rendered alike, so nothing is revealed. */
  | { kind: 'none' }
  | { kind: 'value'; value: number | null; time: string; stale: boolean }

/**
 * The state of a cell: `values` is the object's entry (undefined when the object is absent from the answer), `readAt` when the answer
 * was read (ms), `staleMs` the age after which the value is dimmed. A reading time that cannot be parsed counts as stale.
 */
export const latestCellState = (
  values: Record<string, LatestValue | null> | undefined,
  series: string,
  loaded: boolean,
  readAt: number,
  staleMs: number,
): LatestCellState => {
  if (!loaded) return { kind: 'loading' }
  const v = values?.[series]
  if (!v) return { kind: 'none' }
  const at = Date.parse(v.time)
  return { kind: 'value', value: v.value, time: v.time, stale: !Number.isFinite(at) || readAt - at > staleMs }
}
