// Data of one widget: its queries go into the shared batch (POST /api/dashboards/query), cached by TanStack Query under the resolved
// request; loads only when the widget is in or near the viewport; keeps the previous data while refetching (no layout jank).

import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { useKeel } from '../../context'
import type { DashboardWidget } from '../model/doc'
import type { DashboardQueryResponse, QueryResult } from '../model/wire'
import { batcherOf } from './api'
import type { BatchContext } from './batcher'
import { widgetItems, widgetQueryKey } from './requests'
import { useDashboardRuntime } from './runtime'

export interface WidgetData {
  results: QueryResult[] | undefined
  time: DashboardQueryResponse['time'] | undefined
  /** First load in progress (no data yet). */
  loading: boolean
  /** Refetching in the background (previous data shown). */
  fetching: boolean
  /** The request itself failed (network / 5xx); per-query errors are in `results`. */
  error: unknown
  refetch: () => void
  /** Epoch ms of the data shown. */
  updatedAt: number
}

/** Minimum auto-refresh (seconds): faster refresh settings are raised to this. */
export const MIN_REFRESH_SECONDS = 5

/** Data of `widget` (id `id`) for the surrounding dashboard runtime; `enabled` false (off-screen, collapsed) defers loading. */
export const useDashboardQuery = (id: string, widget: DashboardWidget, width: number, enabled: boolean): WidgetData => {
  const { client } = useKeel()
  const runtime = useDashboardRuntime()
  const context: BatchContext = {
    time: runtime.time,
    ...(Object.keys(runtime.variables).length ? { variables: runtime.variables } : {}),
    ...(runtime.context ? { context: runtime.context } : {}),
  }
  const items = widgetItems(id, widget, width, runtime.crossFilter)
  const refresh = runtime.refresh > 0 ? Math.max(MIN_REFRESH_SECONDS, runtime.refresh) : 0
  const query = useQuery({
    queryKey: widgetQueryKey(context, items),
    queryFn: ({ signal }) => batcherOf(client).enqueue(context, items, signal),
    enabled: enabled && items.length > 0,
    placeholderData: keepPreviousData,
    refetchInterval: refresh > 0 ? refresh * 1000 : false,
    refetchIntervalInBackground: false,
    staleTime: 2_000,
    retry: 1,
  })
  return {
    results: query.data?.results,
    time: query.data?.time,
    loading: query.isPending && items.length > 0,
    fetching: query.isFetching,
    error: query.error,
    refetch: () => void query.refetch(),
    updatedAt: query.dataUpdatedAt,
  }
}

/**
 * Whether an element is in or near (200 px) the viewport. Once seen it stays "seen" for `sticky` (data stays loaded when scrolled
 * away; live streams pause through the `visible` flag instead). Without IntersectionObserver everything counts as visible.
 */
export const useInView = <T extends Element>(rootMargin = '200px'): { ref: (el: T | null) => void; visible: boolean; seen: boolean } => {
  const [state, setState] = useState(() => ({ visible: typeof IntersectionObserver === 'undefined', seen: typeof IntersectionObserver === 'undefined' }))
  const [element, setElement] = useState<T | null>(null)
  const observer = useRef<IntersectionObserver | null>(null)
  useEffect(() => {
    if (!element || typeof IntersectionObserver === 'undefined') return
    observer.current = new IntersectionObserver((entries) => {
      const entry = entries[entries.length - 1]
      if (!entry) return
      setState((s) => (s.visible === entry.isIntersecting && (s.seen || !entry.isIntersecting) ? s : { visible: entry.isIntersecting, seen: s.seen || entry.isIntersecting }))
    }, { rootMargin })
    observer.current.observe(element)
    return () => observer.current?.disconnect()
  }, [element, rootMargin])
  return { ref: setElement, visible: state.visible, seen: state.seen }
}
