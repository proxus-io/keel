// Pure request building of widget queries: cross-filters, per-widget time, query keys (so entity change events refetch them).

import type { DashCriteria, DashboardWidget, WidgetQuery } from '../model/doc'
import type { BatchContext, BatchItem } from './batcher'

/** An ad-hoc filter set by clicking a category / row / slice: applies to entity queries over the same entity. */
export interface CrossFilter {
  entity: string
  field: string
  value: unknown
  /** The widget that set it (it keeps showing every category). */
  source?: string
}

const scalar = (v: unknown): string | number | boolean | null =>
  v === null || typeof v === 'string' || typeof v === 'number' || typeof v === 'boolean' ? v : String(v)

/** The query with the cross-filter ANDed into its filter when it reads the filter's entity (entity queries only). */
export const withCrossFilter = (query: WidgetQuery, filter: CrossFilter | null, widgetId: string): WidgetQuery => {
  if (!filter || filter.source === widgetId || query.source !== 'entity' || query.entity !== filter.entity) return query
  const node: DashCriteria = filter.value === null
    ? { field: filter.field, op: 'isNull' }
    : { field: filter.field, op: 'eq', value: scalar(filter.value) }
  return { ...query, filter: query.filter ? { and: [query.filter, node] } : node }
}

/** Width bucket of a widget (50 px steps): small resizes don't refetch; the server downsamples series to about this many points. */
export const widthBucket = (width: number): number => Math.max(50, Math.ceil(width / 50) * 50)

/** The batch items of one widget (visible and hidden queries: hidden ones may feed others, e.g. compare or expression queries).
 * Expression queries are evaluated in the browser (data/pipeline.ts) and never sent. */
export const widgetItems = (id: string, widget: DashboardWidget, width: number, crossFilter: CrossFilter | null): BatchItem[] =>
  (widget.queries ?? []).filter((q) => q.source !== 'expression').map((q) => ({
    widget: id,
    width: widthBucket(width),
    query: withCrossFilter(q, crossFilter, id),
    ...(widget.time ? { time: widget.time } : {}),
  }))

/**
 * Query key of a widget's data. Under `['keel','entity',E,'groups',…]` when it reads entity E (live change events invalidate the
 * entity's lists and groups: the widget refetches), under `['keel','alarms',…]` for alarm queries, else under `['keel','dashboards']`.
 */
export const widgetQueryKey = (context: BatchContext, items: readonly BatchItem[]): readonly unknown[] => {
  const entity = items.find((i) => i.query.source === 'entity')?.query
  const prefix = entity && entity.source === 'entity'
    ? ['keel', 'entity', entity.entity, 'groups', 'dashboard']
    : items.some((i) => i.query.source === 'alarms')
      ? ['keel', 'alarms', 'dashboard']
      : ['keel', 'dashboards', 'data']
  return [...prefix, context, items]
}

/** Query keys of dashboard widget data (refresh-now invalidates exactly these). */
export const isDashboardDataKey = (key: readonly unknown[]): boolean =>
  (key[1] === 'entity' && key[4] === 'dashboard') || (key[1] === 'alarms' && key[2] === 'dashboard') || (key[1] === 'dashboards' && key[2] === 'data')
