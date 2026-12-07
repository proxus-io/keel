import type { AggregateSpec, Criteria, DatePeriod } from '../../api/criteriaTypes'
import type { ChartWidgetMeta, DashboardMeta, KpiPeriod, KpiWidgetMeta, ListWidgetMeta } from '../../api/dashboardTypes'
import { localDate } from '../../api/periods'
import { aggregateKey, type EntityMeta, type GroupResult, type QueryRequest, type SortSpec } from '../../api/types'
import { countField, memberByName } from '../../model'
import type { ZoneMode } from '../../api/calendarTypes'

/** The request with the dashboard's zone mode (entities with a business zone; none: the server default). */
export const withZoneMode = (request: QueryRequest, zoneMode: ZoneMode | undefined): QueryRequest =>
  zoneMode ? { ...request, zoneMode } : request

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

/** A date / date-time literal of the member's type (dates as the local `YYYY-MM-DD` in `zone`, date-times as ISO-8601 instants). */
const literal = (entity: EntityMeta, member: string, at: number, zone: string): string =>
  memberByName(entity, member)?.dataType === 'date' ? localDate(at, zone) : new Date(at).toISOString()

/** The current and previous relative period of a calendar KPI comparison. */
const periods: Record<KpiPeriod, [DatePeriod, DatePeriod]> = {
  day: ['today', 'yesterday'],
  week: ['thisWeek', 'lastWeek'],
  month: ['thisMonth', 'lastMonth'],
  quarter: ['thisQuarter', 'lastQuarter'],
  year: ['thisYear', 'lastYear'],
}

/**
 * The totals requests of a KPI: the current value and, with `compare`, the previous period (both together with the widget filter).
 * Rolling `days`: the last `days` days of the member against the `days` days before (date members cut at local dates of `zone`, the
 * viewer zone). Calendar `period`: `inPeriod` tokens (this week so far against last week), resolved by the server in the viewer zone or
 * the comparison's `timeZone`.
 */
export const kpiRequests = (entity: EntityMeta, widget: KpiWidgetMeta, now: number, zone = 'UTC', zoneMode?: ZoneMode): { current: QueryRequest; previous: QueryRequest | null } => {
  const { current, previous } = kpiBaseRequests(entity, widget, now, zone)
  return { current: withZoneMode(current, zoneMode), previous: previous && withZoneMode(previous, zoneMode) }
}

const kpiBaseRequests = (entity: EntityMeta, widget: KpiWidgetMeta, now: number, zone: string): { current: QueryRequest; previous: QueryRequest | null } => {
  const spec = widgetAggregate(widget)
  // A request without groupBy and aggregates is a rows query: a count asks for count(key) to get totals (like the list's row count).
  const counter = countField(entity)
  const aggregates: AggregateSpec[] = spec ? [spec] : counter ? [{ field: counter, fn: 'count' }] : []
  const compare = widget.compare
  if (!compare) return { current: { filter: widget.filter ?? null, aggregates }, previous: null }
  if (compare.period) {
    const [thisPeriod, lastPeriod] = periods[compare.period]
    const anchor = compare.timeZone ? { timeZone: compare.timeZone } : {}
    const inPeriod = (period: DatePeriod): Criteria => ({ field: compare.member, op: 'inPeriod', period })
    return {
      current: { filter: and(widget.filter, inPeriod(thisPeriod)), aggregates, ...anchor },
      previous: { filter: and(widget.filter, inPeriod(lastPeriod)), aggregates, ...anchor },
    }
  }
  const days = compare.days ?? 1
  const start = now - days * DAY
  const before = start - days * DAY
  const since = (at: number): Criteria => ({ field: compare.member, op: 'ge', value: literal(entity, compare.member, at, zone) })
  const until = (at: number): Criteria => ({ field: compare.member, op: 'lt', value: literal(entity, compare.member, at, zone) })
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

/** Remembers the caption of one start-page choice (runtime dashboards: `dash-{uuid}`). */
export const rememberStartPageCaption = (choice: string, caption: string): void => {
  startPageCaptions.set(choice, caption)
}

/** The caption of a start-page choice that is a dashboard (null: unknown, e.g. hidden from the caller). */
export const startPageCaption = (choice: string): string | null => startPageCaptions.get(choice) ?? null
