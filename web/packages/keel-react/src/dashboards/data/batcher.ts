// Batches widget queries into POST /api/dashboards/query: every widget that asks within the same short window (one render pass,
// the same time / variables / context) shares one request of at most 64 queries; one widget's queries never split across requests.

import type { DashboardQueryRequest, DashboardQueryResponse, QueryResult } from '../model/wire'

/** Max queries per request (server limit). */
export const MAX_BATCH = 64

export type BatchContext = Omit<DashboardQueryRequest, 'queries'>
export type BatchItem = DashboardQueryRequest['queries'][number]

export interface WidgetBatchResult {
  time: DashboardQueryResponse['time']
  results: QueryResult[]
}

export type SendBatch = (request: DashboardQueryRequest, signal?: AbortSignal) => Promise<DashboardQueryResponse>

interface Pending {
  items: BatchItem[]
  resolve: (r: WidgetBatchResult) => void
  reject: (e: unknown) => void
  signal?: AbortSignal
}

export interface QueryBatcher {
  /** Queues one widget's queries; resolves with that widget's results (in the order the server returns them). */
  enqueue(context: BatchContext, items: BatchItem[], signal?: AbortSignal): Promise<WidgetBatchResult>
  /** Sends everything queued now (tests). */
  flush(): void
}

/** Splits widgets into requests of ≤ `max` queries, keeping each widget whole (a widget with more than `max` gets its own request). */
export const chunkWidgets = <T extends { items: unknown[] }>(pending: readonly T[], max = MAX_BATCH): T[][] => {
  const chunks: T[][] = []
  let current: T[] = []
  let size = 0
  for (const p of pending) {
    if (size > 0 && size + p.items.length > max) {
      chunks.push(current)
      current = []
      size = 0
    }
    current.push(p)
    size += p.items.length
  }
  if (current.length > 0) chunks.push(current)
  return chunks
}

const abortError = () => new DOMException('The query was cancelled.', 'AbortError')

export const createQueryBatcher = (send: SendBatch, options: { delayMs?: number; max?: number } = {}): QueryBatcher => {
  const delay = options.delayMs ?? 10
  const groups = new Map<string, { context: BatchContext; pending: Pending[] }>()
  let timer: ReturnType<typeof setTimeout> | null = null

  const dispatch = (context: BatchContext, pending: Pending[]) => {
    const live = pending.filter((p) => {
      if (p.signal?.aborted) {
        p.reject(abortError())
        return false
      }
      return true
    })
    for (const chunk of chunkWidgets(live, options.max ?? MAX_BATCH)) {
      const request: DashboardQueryRequest = { ...context, queries: chunk.flatMap((p) => p.items) }
      // The request is cancelled only when every widget in it gave up.
      const controller = new AbortController()
      let open = chunk.length
      for (const p of chunk) {
        p.signal?.addEventListener('abort', () => {
          if (--open === 0) controller.abort()
        }, { once: true })
      }
      send(request, controller.signal).then(
        (response) => {
          for (const p of chunk) {
            const widgets = new Set(p.items.map((i) => i.widget))
            p.resolve({ time: response.time, results: response.results.filter((r) => widgets.has(r.widget)) })
          }
        },
        (error: unknown) => {
          for (const p of chunk) p.reject(error)
        },
      )
    }
  }

  const flush = () => {
    if (timer !== null) clearTimeout(timer)
    timer = null
    const all = [...groups.values()]
    groups.clear()
    for (const g of all) dispatch(g.context, g.pending)
  }

  return {
    enqueue(context, items, signal) {
      if (signal?.aborted) return Promise.reject(abortError())
      return new Promise<WidgetBatchResult>((resolve, reject) => {
        const key = JSON.stringify([context.time, context.variables ?? null, context.context ?? null])
        let group = groups.get(key)
        if (!group) {
          group = { context, pending: [] }
          groups.set(key, group)
        }
        group.pending.push({ items, resolve, reject, signal })
        timer ??= setTimeout(flush, delay)
      })
    },
    flush,
  }
}
