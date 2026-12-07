import type { AggregateSpec, Criteria } from '../../api/criteriaTypes'
import type { ChartWidgetMeta, DashboardMeta, KpiWidgetMeta, ListWidgetMeta } from '../../api/dashboardTypes'
import { aggregateKey, type EntityMeta, type GroupResult, type QueryRequest, type SortSpec } from '../../api/types'
import { countField, memberByName } from '../../model'

/** The aggregate a KPI / chart asks for (count uses the key, or the time member of telemetry). Null when nothing can be counted. */
export const widgetAggregate = (widget: Pick<KpiWidgetMeta, 'aggregate' | 'member'>): AggregateSpec | null => {
  if (widget.aggregate === 'count') return null
  return widget.member ? { field: widget.member, fn: widget.aggregate } : null
}

/** The value of a totals / group row for the widget's aggregate (count: the row count). */
export const aggregateValue = (group: GroupResult | undefined, spec: AggregateSpec | null): number | null => {
  if (!group) return null
  if (spec === null) return group.count
  return group.aggregates[aggregateKey(spec)] ?? null
}

const and = (...parts: (Criteria | null | undefined)[]): Criteria | null => {
  const list = parts.filter((p): p is Criteria => p !== null && p !== undefined)
  return list.length === 0 ? null : list.length === 1 ? (list[0] as Criteria) : { and: list }
}

const DAY = 86_400_000

/** A date / date-time literal of the member's type (dates as `YYYY-MM-DD` in UTC, date-times as ISO-8601). */
const literal = (entity: EntityMeta, member: string, at: number): string => {
  const iso = new Date(at).toISOString()
  return memberByName(entity, member)?.dataType === 'date' ? iso.slice(0, 10) : iso
}

/**
 * The totals requests of a KPI: the current value and, with `compare`, the previous period. With compare, the current value covers the
 * last `days` days of the member and the previous one the `days` days before (both together with the widget filter).
 */
export const kpiRequests = (entity: EntityMeta, widget: KpiWidgetMeta, now: number): { current: QueryRequest; previous: QueryRequest | null } => {
  const spec = widgetAggregate(widget)
  // A request without groupBy and aggregates is a rows query: a count asks for count(key) to get totals (like the list's row count).
  const counter = countField(entity)
  const aggregates: AggregateSpec[] = spec ? [spec] : counter ? [{ field: counter, fn: 'count' }] : []
  const compare = widget.compare
  if (!compare) return { current: { filter: widget.filter ?? null, aggregates }, previous: null }
  const start = now - compare.days * DAY
  const before = start - compare.days * DAY
  const since = (at: number): Criteria => ({ field: compare.member, op: 'ge', value: literal(entity, compare.member, at) })
  const until = (at: number): Criteria => ({ field: compare.member, op: 'lt', value: literal(entity, compare.member, at) })
  return {
    current: { filter: and(widget.filter, since(start)), aggregates },
    previous: { filter: and(widget.filter, since(before), until(start)), aggregates },
  }
}

/** Relative change from `previous` to `current` (null when there is nothing to compare: missing or zero base). */
export const changeOf = (current: number | null, previous: number | null): number | null =>
  current === null || previous === null || previous === 0 ? null : (current - previous) / Math.abs(previous)

/** The groups request of a chart. */
export const chartRequest = (widget: ChartWidgetMeta): QueryRequest => {
  const spec = widgetAggregate(widget)
  return { filter: widget.filter ?? null, groupBy: widget.groupBy, aggregates: spec ? [spec] : [] }
}

export interface ChartPoint {
  key: string
  label: string
  value: number
}

/**
 * Chart points from groups: largest first, the first `top` kept and the rest summed into one "others" point (labelled by the caller).
 * Null group keys are labelled `empty`.
 */
export const chartPoints = (
  groups: readonly GroupResult[], spec: AggregateSpec | null, top: number, label: (key: GroupResult['key']) => string, others: string,
): ChartPoint[] => {
  const points = groups
    .map((g) => ({ key: String(g.key ?? ''), label: label(g.key), value: aggregateValue(g, spec) ?? 0 }))
    .sort((a, b) => b.value - a.value)
  if (points.length <= top) return points
  const kept = points.slice(0, top)
  const rest = points.slice(top).reduce((sum, p) => sum + p.value, 0)
  return [...kept, { key: '$others', label: others, value: spec?.fn === 'avg' || spec?.fn === 'min' || spec?.fn === 'max' ? Number.NaN : rest }]
    .filter((p) => !Number.isNaN(p.value))
}

/** The rows request of a list widget: the view's columns (the key for links), the widget sort (else the view's) and `take` rows. */
export const listRequest = (entity: EntityMeta, widget: ListWidgetMeta, fields: readonly string[], viewSort?: SortSpec[]): QueryRequest => {
  const key = countField(entity)
  const select = key && !fields.includes(key) ? [key, ...fields] : [...fields]
  const sort = widget.sort ? [{ field: widget.sort.field, desc: widget.sort.desc }] : (viewSort ?? [])
  return { filter: widget.filter ?? null, sort, select, take: widget.take }
}

/** Every entity a dashboard reads (refresh invalidates exactly these). */
export const dashboardEntities = (dashboard: DashboardMeta): string[] => [
  ...new Set(dashboard.widgets.flatMap((w) => (w.kind === 'text' ? [] : [w.entity]))),
]

/** The start-page setting value of a dashboard (`.` is not allowed in setting choices) and back. */
export const startPageChoice = (dashboardId: string): string => dashboardId.replace(/\./g, '-')
export const dashboardOfChoice = (dashboards: readonly Pick<DashboardMeta, 'id'>[], choice: string): string | null =>
  dashboards.find((d) => startPageChoice(d.id) === choice)?.id ?? null

const startPageCaptions = new Map<string, string>()

/** Remembers the dashboards' captions for the start-page setting's choice labels (the settings page has no meta of its own). */
export const rememberDashboardCaptions = (dashboards: readonly Pick<DashboardMeta, 'id' | 'caption'>[]): void => {
  for (const d of dashboards) startPageCaptions.set(startPageChoice(d.id), d.caption)
}

/** The caption of a start-page choice that is a dashboard (null: unknown, e.g. hidden from the caller). */
export const startPageCaption = (choice: string): string | null => startPageCaptions.get(choice) ?? null
