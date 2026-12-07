import { useEffect, useMemo, useRef, useState } from 'react'
import { crit } from '../../api/criteria'
import { useQueryClient } from '@tanstack/react-query'
import { KeelApiError } from '../../api/client'
import { fetchRows, keelKeys, useGroups, useInfiniteRows } from '../../api/hooks'
import type { AggregateSpec, CollectionSource, Criteria, EntityMeta, GroupResult, QueryRequest, Row, Scalar, SortSpec } from '../../api/types'
import { useKeel } from '../../context'
import { countField } from '../../model'
import { groupCriteria, rowsRequest, type TimeRange } from './filterModel'

export interface GroupPageState {
  rows: Row[]
  next: string | null
  loading: boolean
  loaded: boolean
  error?: unknown
}

export const groupId = (key: Scalar | undefined): string => JSON.stringify(key ?? null)

/** Items of the virtualized grid body: data rows, group header rows and per-group "more" rows. */
export type GridItem =
  /** `index` is the row's position in the table data (and row model). */
  | { type: 'row'; row: Row; key: string; index: number }
  | { type: 'group'; group: GroupResult; key: string; expanded: boolean }
  /** Placeholder after a group's loaded rows: more pages to load, a load in progress, or a failed load (`error`, retryable). */
  | { type: 'more'; groupKey: string; group: GroupResult; loading: boolean; error?: unknown; key: string }

export interface ListDataInput {
  entity: EntityMeta
  filter: Criteria | null
  sort: readonly SortSpec[]
  groupBy: string | null
  groupAggregates: AggregateSpec[]
  timeRange: TimeRange | null
  pageSize: number
  rowKey: (row: Row, index: number) => string
  /** The elements of one owner object's collection instead of the whole entity. */
  source?: CollectionSource | null
  /** Footer totals (aggregates over the whole filtered set); empty = no footer query. */
  totals?: AggregateSpec[]
  /** False defers every request (e.g. until the default variant is known, avoiding a double fetch). */
  enabled?: boolean
  /** False skips the flat rows only (a tree view loads its own levels); totals still load. */
  rowsEnabled?: boolean
}

/**
 * Server-side row model of a list: keyset-paged rows (flat), or groups with lazily loaded, keyset-paged rows per expanded
 * group (grouped). Also loads the total count of the filtered set.
 */
export function useListData(input: ListDataInput) {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  const { entity, filter, sort, groupBy, groupAggregates, timeRange, pageSize, rowKey, source = null, enabled = true, rowsEnabled = true, totals: footerSpecs = [] } = input
  const telemetryReady = enabled && (entity.kind !== 'telemetry' || !!timeRange)
  const base = rowsRequest({ entity, filter, sort, take: pageSize, timeRange })
  const range: Pick<QueryRequest, 'from' | 'to'> = entity.kind === 'telemetry' && timeRange ? timeRange : {}

  const flat = useInfiniteRows(entity, base, telemetryReady && !groupBy && rowsEnabled, source)

  const counter = countField(entity)
  const totals = useGroups(
    entity,
    { ...(filter ? { filter } : {}), aggregates: counter ? [{ field: counter, fn: 'count' }] : [], ...range },
    telemetryReady && !!counter,
    source,
  )

  // Footer totals: a separate query (a failing aggregate must not cost the row count); the server re-checks every field.
  const footer = useGroups(
    entity,
    { ...(filter ? { filter } : {}), aggregates: footerSpecs, ...range },
    telemetryReady && footerSpecs.length > 0,
    source,
  )

  const groupsRequest: QueryRequest = {
    ...(filter ? { filter } : {}),
    groupBy: groupBy ?? null,
    aggregates: groupAggregates,
    sort: groupBy ? [{ field: groupBy }] : [],
    ...range,
  }
  const groups = useGroups(entity, groupsRequest, telemetryReady && !!groupBy, source)

  // Per-group pages. Reset whenever the query shape changes (derived-state reset during render).
  const signature = JSON.stringify([base, groupBy, source])
  const [state, setState] = useState<{ signature: string; pages: Record<string, GroupPageState>; expanded: string[] }>({
    signature,
    pages: {},
    expanded: [],
  })
  if (state.signature !== signature) setState({ signature, pages: {}, expanded: [] })
  // The generation (query shape + refresh count) changes with the signature and on every refresh: responses of an older
  // generation are dropped. `pages` mirrors the latest page state, so a load started from an older render (e.g. a Retry
  // button) never acts on stale page state.
  const latest = useRef({ signature, refreshes: 0, pages: state.pages })
  const inFlight = useRef(new Set<string>())
  const generation = () => `${latest.current.signature}#${latest.current.refreshes}`
  useEffect(() => {
    latest.current.signature = signature
    latest.current.pages = state.pages
  }, [signature, state.pages])

  /**
   * Loads the next page of a group (`fresh`: its first page again, replacing the loaded rows). A failure keeps the rows and the
   * cursor and is stored on the page (`error`): the grid then shows a Retry instead of loading forever or silently ending.
   */
  const loadGroupPage = async (key: Scalar | undefined, fresh = false) => {
    if (!groupBy) return
    const id = groupId(key)
    const started = generation()
    const flight = `${started}|${id}`
    const page = fresh ? undefined : latest.current.pages[id]
    if (inFlight.current.has(flight) || (page?.loaded && !page.next && !page.error)) return
    inFlight.current.add(flight)
    const patchPage = (update: (prev: GroupPageState | undefined) => GroupPageState) => {
      if (generation() !== started) return
      setState((s) => {
        const pages = { ...s.pages, [id]: update(s.pages[id]) }
        latest.current.pages = pages
        return { ...s, pages }
      })
    }
    patchPage((prev) => ({ rows: fresh ? [] : (prev?.rows ?? []), next: fresh ? null : (prev?.next ?? null), loaded: !fresh && !!prev?.loaded, loading: true }))
    try {
      const request: QueryRequest = { ...base, filter: crit.and(base.filter, groupCriteria(groupBy, key)), after: page?.next ?? null }
      const result = await fetchRows(client, entity, request, source)
      patchPage((prev) => ({ rows: [...(fresh ? [] : (prev?.rows ?? [])), ...result.rows], next: result.next, loaded: true, loading: false }))
    } catch (error) {
      patchPage((prev) => ({ rows: prev?.rows ?? [], next: prev?.next ?? null, loaded: !!prev?.loaded, loading: false, error }))
    } finally {
      inFlight.current.delete(flight)
    }
  }

  const toggleGroup = (key: Scalar | undefined) => {
    const id = groupId(key)
    const isOpen = state.expanded.includes(id)
    setState((s) => ({ ...s, expanded: isOpen ? s.expanded.filter((e) => e !== id) : [...s.expanded, id] }))
    if (!isOpen && !state.pages[id]) void loadGroupPage(key)
  }

  // Flattened grid items + the rows they reference (the table's data). Memoized explicitly: the arrays feed TanStack
  // Table, whose row model is rebuilt whenever `data` changes identity (O(n) for 100k+ loaded rows).
  const groupList = groups.data?.groups
  const flatPages = flat.data?.pages
  const { items, rows } = useMemo(() => {
    const items: GridItem[] = []
    const rows: Row[] = []
    if (groupBy) {
      for (const group of groupList ?? []) {
        const id = groupId(group.key)
        const expanded = state.expanded.includes(id)
        items.push({ type: 'group', group, key: `g:${id}`, expanded })
        if (!expanded) continue
        const page = state.pages[id]
        for (const row of page?.rows ?? []) {
          items.push({ type: 'row', row, key: `r:${id}:${rowKey(row, rows.length)}`, index: rows.length })
          rows.push(row)
        }
        if (!page || page.loading || page.next || page.error)
          items.push({ type: 'more', groupKey: id, group, loading: !page || page.loading, error: page?.loading ? undefined : page?.error, key: `m:${id}` })
      }
    } else {
      for (const page of flatPages ?? []) {
        for (const row of page.rows) {
          items.push({ type: 'row', row, key: `r:${rowKey(row, rows.length)}`, index: rows.length })
          rows.push(row)
        }
      }
    }
    return { items, rows }
  }, [groupBy, groupList, flatPages, state.expanded, state.pages, rowKey])

  const refresh = async () => {
    // A new generation: in-flight group loads of the previous one are ignored; expanded groups reload from their first page.
    latest.current.refreshes += 1
    latest.current.pages = {}
    setState({ signature, pages: {}, expanded: state.expanded })
    for (const id of state.expanded) {
      const group = groups.data?.groups.find((g) => groupId(g.key) === id)
      if (group) void loadGroupPage(group.key, true)
    }
    // Without flat rows (a tree view), the loaded tree levels are refreshed instead (they are cached as rows of the entity).
    const rows = rowsEnabled
      ? flat.refetch()
      : queryClient.invalidateQueries({ queryKey: keelKeys.entity(entity.id), predicate: (q) => q.queryKey[3] === 'rows' })
    await Promise.all([groupBy ? groups.refetch() : rows, totals.refetch(), footerSpecs.length > 0 ? footer.refetch() : null])
  }

  // A failed next page is reported separately (the grid shows it with a Retry under the loaded rows). A 4xx means the cursor
  // itself is unusable (e.g. signed with a rotated key): retrying it cannot succeed, so the list restarts from its first page.
  const nextPageError = !groupBy && flat.isFetchNextPageError ? flat.error : null
  const retryNextPage = () => {
    if (nextPageError instanceof KeelApiError && nextPageError.status >= 400 && nextPageError.status < 500)
      void queryClient.resetQueries({
        queryKey: source ? keelKeys.collectionRows(entity.id, source, base) : keelKeys.rows(entity.id, base),
        exact: true,
      })
    else void flat.fetchNextPage()
  }

  const total = totals.data?.groups[0]?.count
  return {
    items,
    rows,
    total,
    footer,
    flat,
    groups,
    groupPages: state.pages,
    toggleGroup,
    loadGroupPage,
    refresh,
    isLoading: groupBy ? groups.isLoading : flat.isLoading,
    isFetching: groupBy ? groups.isFetching : flat.isFetching,
    error: groupBy ? groups.error : nextPageError ? null : flat.error,
    nextPageError,
    retryNextPage,
    hasMore: groupBy ? false : !!flat.hasNextPage,
    telemetryReady,
  }
}
