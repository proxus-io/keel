// Runtime dashboard document (wire contract, schema "keel.dashboard/v1"). The server stores and validates exactly this shape
// (src/Keel.Runtime/Dashboards/DashboardDocument*.cs mirrors it); the builder edits it and the viewer renders it.
// Every widget query runs with the VIEWER's permissions; the document never carries data or credentials.

import type { Criteria } from '../../api/criteriaTypes'

export const DASHBOARD_SCHEMA = 'keel.dashboard/v1'

/** Text in one or more languages: a plain string or { en, tr, ... } (resolved: exact tag, language, en, first). */
export type LocalText = string | Record<string, string>

export interface DashboardDoc {
  schema: typeof DASHBOARD_SCHEMA
  title: LocalText
  description?: LocalText
  tags?: string[]
  /** Folder path, '/'-separated (e.g. "Plants/Istanbul"); empty = root. */
  folder?: string
  time: DashboardTime
  variables?: DashboardVariable[]
  /** Widgets by id (ids: [A-Za-z][A-Za-z0-9_-]{0,63}). */
  elements: Record<string, DashboardWidget>
  layout: DashboardLayout
  /** Opened from an object's detail view, the dashboard binds that object to the variable `this` (context dashboards). */
  context?: { entity: string }
  links?: DashboardLink[]
  /** Kiosk/TV defaults. */
  kiosk?: { density?: 'normal' | 'tv'; theme?: 'auto' | 'dark' | 'light' }
}

// ---- time ------------------------------------------------------------------------------------------------------------------

/**
 * Time range of the dashboard. `from`/`to`: relative tokens or ISO instants.
 * Relative: "now", "now-15m", "now-6h", "now-7d" (units s m h d w M y), or a period token of the criteria language
 * ("today", "yesterday", "thisWeek", "lastWeek", "thisMonth", "lastMonth", "thisQuarter", "thisYear", "thisShift", "lastShift",
 * "productionDay", "lastProductionDay") given as from with to omitted.
 */
export interface DashboardTime {
  from: string
  to?: string
  /** Anchor of day/shift cuts and displayed times: business (per object zone, default) | viewer | tenant | utc | an IANA id. */
  zone?: 'business' | 'viewer' | 'tenant' | 'utc' | string
  /** Auto refresh of query widgets in seconds (0 = off; >= 5). Live widgets stream regardless. */
  refresh?: number
  /** Quick ranges offered in the picker (same token syntax as from). */
  quickRanges?: string[]
  /** Viewers may change the range (default true). */
  editable?: boolean
}

// ---- variables -------------------------------------------------------------------------------------------------------------

export type DashboardVariable =
  | ObjectVariable
  | ChoiceVariable
  | TextVariable

interface VariableBase {
  /** Referenced as $name in widget filters (criteria node {"field":"Machine","op":"in","param":"name"} — the server substitutes the values) and text ("${name}"). */
  name: string
  label?: LocalText
  hidden?: boolean
}

/** Objects of an entity the viewer can read (ids); the picker lists them with the entity's display member. */
export interface ObjectVariable extends VariableBase {
  kind: 'object'
  entity: string
  filter?: DashCriteria
  /** Chained: restrict to objects whose member `parentMember` is in variable `parent`. */
  parent?: string
  parentMember?: string
  multi?: boolean
  includeAll?: boolean
  default?: string[] | 'all' | 'first'
}

export interface ChoiceVariable extends VariableBase {
  kind: 'choice'
  options: { value: string; label?: LocalText }[]
  multi?: boolean
  default?: string[]
}

export interface TextVariable extends VariableBase {
  kind: 'text'
  default?: string
}

// ---- layout ----------------------------------------------------------------------------------------------------------------

/** 24-column grid; row height 30 px. Sections are collapsible rows (an empty title = untitled top section). */
export interface DashboardLayout {
  kind: 'grid'
  sections: DashboardSection[]
}

export interface DashboardSection {
  id: string
  title?: LocalText
  collapsed?: boolean
  items: GridItem[]
}

export interface GridItem {
  element: string
  x: number
  y: number
  w: number
  h: number
}

export interface DashboardLink {
  title: LocalText
  /** Another runtime dashboard (id) or code dashboard ("Module.Name"), an app route ("/orders"), or an absolute https URL. */
  target: string
  keepTime?: boolean
  keepVariables?: boolean
}

// ---- widgets ---------------------------------------------------------------------------------------------------------------

export type WidgetType =
  | 'timeseries' // lines/areas/bars over time, multiple queries, thresholds as bands, live streaming
  | 'stat' // big value + optional sparkline + delta vs previous period
  | 'gauge' // radial gauge with threshold arcs
  | 'bargauge' // horizontal/vertical bar gauges, one per series/object
  | 'state' // lamp/status tile(s) from value mappings
  | 'statetimeline' // state bands over time per object/series
  | 'bar' // categorical bars (group by), top-N, production-day/shift buckets
  | 'pie' // pie/donut
  | 'table' // rows or groups of an entity / latest values per object
  | 'list' // a Keel list view of an entity (columns of a named view), click → detail
  | 'alarms' // alarm list with severity filter, ack via normal commands
  | 'markdown'
  | 'image'
  | 'links'
  | 'clock' // clock in a zone + current shift/production day

export interface DashboardWidget {
  type: WidgetType
  title?: LocalText
  description?: LocalText
  /** Data queries (A, B, C...); empty for markdown/image/links/clock. */
  queries?: WidgetQuery[]
  /** Overrides the dashboard time for this widget ("now-1h", "today"...); hideTime hides the badge. */
  time?: { from: string; to?: string; zone?: string }
  fieldConfig?: FieldConfig
  /** Type-specific options (see WidgetOptions in widgetOptions.ts of the renderer); validated loosely on the server (JSON object ≤ 16 KB). */
  options?: Record<string, unknown>
  /** Drill-down: clicking a value/row/series opens a link; templating ${__value}, ${__id}, ${__entity}, ${__time}, ${var}. */
  links?: DashboardLink[]
  /** Cross-filter: clicking a category/row sets an ad-hoc filter on widgets over the same entity (default true for bar/pie/table). */
  crossFilter?: boolean
  /** Applied in order to the frames of the visible queries (after expression queries, before rendering); ≤ 20. See Transformation. */
  transformations?: Transformation[]
}

/** One query of a widget. Executed by POST /api/dashboards/query as the viewer. */
export type WidgetQuery =
  | EntityQuery
  | TelemetryQuery
  | LatestQuery
  | ObjectSeriesQuery
  | AlarmQuery
  | ExpressionQuery

interface QueryBase {
  /** "A", "B", ... unique within the widget. */
  ref: string
  hidden?: boolean
}

/** Rows, groups or totals of an entity (PostgreSQL or telemetry entity): the list query API. */
export interface EntityQuery extends QueryBase {
  source: 'entity'
  entity: string
  filter?: DashCriteria
  /** Restrict the dashboard time range to this date/date-time member (omit = no time restriction). */
  timeField?: string
  groupBy?: string
  aggregates?: { field?: string; fn: 'count' | 'sum' | 'avg' | 'min' | 'max' }[]
  select?: string[]
  sort?: { field: string; desc?: boolean }[]
  take?: number
  /** Compare with the previous period of the same length (stat widgets). */
  compare?: boolean
}

/** Bucketed series of a telemetry entity (ClickHouse): the /series API. */
export interface TelemetryQuery extends QueryBase {
  source: 'telemetry'
  entity: string
  filter?: DashCriteria
  series: { field: string; fn: 'avg' | 'min' | 'max' | 'sum' | 'count' | 'last' }[]
  splitBy?: string
  top?: number
  /** "auto" (by width), a width ("1m", "1h"), "productionDay" or "shift". */
  bucket?: string
  /** Stream new values: last = latest value per series, window = min/max/last per tick (keeps spikes). */
  live?: { mode: 'last' | 'window'; maxHz?: number }
}

/** Latest value of [TimeSeries] series of objects (the /series/latest API). */
export interface LatestQuery extends QueryBase {
  source: 'latest'
  entity: string
  /** Object ids or a variable reference {"param":"machine"}. */
  ids: string[] | { param: string }
  series?: string[]
  within?: '15m' | '1h' | '24h' | '7d' | '30d'
  live?: { mode: 'last'; maxHz?: number }
}

/** [TimeSeries] series of one object over the dashboard time. */
export interface ObjectSeriesQuery extends QueryBase {
  source: 'objectSeries'
  entity: string
  id: string | { param: string }
  series: { field: string; fn: 'avg' | 'min' | 'max' | 'sum' | 'count' | 'last' }[]
  bucket?: string
  live?: { mode: 'last' | 'window'; maxHz?: number }
}

export interface AlarmQuery extends QueryBase {
  source: 'alarms'
  /** active = condition present (active, acknowledged); unacknowledged = active or cleared; all = every state incl. closed; omitted = open. */
  state?: 'active' | 'unacknowledged' | 'all'
  /** Severities of the alarm model (info < warning < critical). */
  minSeverity?: 'info' | 'warning' | 'critical'
  entity?: string
  ids?: string[] | { param: string }
  take?: number
}

/**
 * Math over the other queries of the widget, evaluated in the browser after their data arrived (live updates included); never sent
 * to the server. Grammar and functions: see "Expressions" below. `$A` is every numeric field of query A, `$A.field` / `$A["Sum(Price)"]`
 * one of them. Operands pair by series label (split key, else field name; a single series is broadcast) and by index (time for time
 * frames, the category / id for group and latest frames; inner join). Reducers (`avg($A)`) turn each series into one value.
 * The result is a time frame when the operands are time series, a category frame for groups, a one-row frame for scalars.
 * Typical use: the operand queries are hidden (`hidden: true`), the expression is shown.
 */
export interface ExpressionQuery extends QueryBase {
  source: 'expression'
  /** ≤ 1024 characters; may reference queries of the same widget by ref (also other expression queries, no cycles). */
  expression: string
  /** Display name of the result field(s) (default: the ref). */
  name?: LocalText
  /** Unit of the result (e.g. "percent"); field config may override. */
  unit?: string
}

// ---- transformations (client side, applied in order) -----------------------------------------------------------------------
//
// Fields are referenced by name, or by display label when no name matches (caption, or "name · series" of a split series).
// A transformation with `ref` applies to that query's frame only; without, to every frame (join and reduce merge all frames into one,
// which keeps the first frame's ref). A transformation that fails (bad expression, missing field) is skipped and reported on the
// widget; `disabled` ones are skipped silently.

interface TransformationBase {
  disabled?: boolean
}

/** A new field per row from an expression over the frame's fields (row context: no $refs). */
export interface CalculateFieldTransformation extends TransformationBase {
  kind: 'calculateField'
  expression: string
  /** Name of the new field (≤ 64 characters, unique in the frame). */
  alias: string
  unit?: string
  ref?: string
  /** Keep only the time / label fields and the new one (default false). */
  replace?: boolean
}

/** Keeps the rows where the expression is true (row context). */
export interface FilterRowsTransformation extends TransformationBase {
  kind: 'filterRows'
  expression: string
  ref?: string
}

/** Hides, renames and orders fields. */
export interface OrganizeTransformation extends TransformationBase {
  kind: 'organize'
  exclude?: string[]
  /** Field → display name. */
  rename?: Record<string, LocalText>
  /** Fields listed first, in this order; the rest keep their order. */
  order?: string[]
  ref?: string
}

export interface SortByTransformation extends TransformationBase {
  kind: 'sortBy'
  field: string
  desc?: boolean
  ref?: string
}

export interface LimitTransformation extends TransformationBase {
  kind: 'limit'
  /** 1–10000 rows. */
  count: number
  ref?: string
}

export type TransformAggregate = 'count' | 'sum' | 'avg' | 'min' | 'max' | 'first' | 'last'

/** Groups rows by fields and aggregates the others. */
export interface GroupByTransformation extends TransformationBase {
  kind: 'groupBy'
  by: string[]
  aggregates: { field: string; fn: TransformAggregate }[]
  ref?: string
}

/** Joins all frames into one on a field (default: the time field). */
export interface JoinTransformation extends TransformationBase {
  kind: 'join'
  on?: string
  /** inner: rows present in every frame; outer (default): all rows, missing values null. */
  mode?: 'inner' | 'outer'
}

/** Every numeric field / series of all frames becomes one row: "Field" (label) and one number field per calc. */
export interface ReduceTransformation extends TransformationBase {
  kind: 'reduce'
  /** 1–10 calcs (ReduceCalc of the renderer: last, lastNotNull, first, min, max, mean, sum, count, delta, range). */
  calcs: string[]
}

/** Row × column matrix: one row per value of `row`, one field per value of `column` (≤ 200), cells aggregated from `value`. */
export interface PivotTransformation extends TransformationBase {
  kind: 'pivot'
  row: string
  column: string
  value: string
  /** Default sum. */
  fn?: TransformAggregate
  ref?: string
}

export type Transformation =
  | CalculateFieldTransformation
  | FilterRowsTransformation
  | OrganizeTransformation
  | SortByTransformation
  | LimitTransformation
  | GroupByTransformation
  | JoinTransformation
  | ReduceTransformation
  | PivotTransformation

// ---- field config ----------------------------------------------------------------------------------------------------------

export interface FieldConfig {
  defaults?: FieldDefaults
  /** Per series/field: match by query ref, field name or series key. */
  overrides?: { match: { ref?: string; field?: string; series?: string }; set: FieldDefaults }[]
}

export interface FieldDefaults {
  displayName?: LocalText
  /** UCUM unit or "percent", "currency", "duration"; converted for display per ui.unitSystem when convertible. */
  unit?: string
  decimals?: number
  min?: number
  max?: number
  /** Ascending steps; the first step's value is null (base). Colors: theme tokens ("green", "red.6") or CSS colors. */
  thresholds?: { value: number | null; color: string }[]
  thresholdsStyle?: 'off' | 'line' | 'area'
  /** Value → text/color (state lamps, state timelines). */
  mappings?: ValueMapping[]
  color?: { mode: 'palette' | 'fixed' | 'thresholds'; fixed?: string }
  noValue?: string
  /** Time series y axis of the field (default automatic: one axis per unit). */
  axisPlacement?: 'left' | 'right' | 'hidden'
  /** The y axis shows at least down to this value (extends when the data goes lower). */
  axisSoftMin?: number
  /** The y axis shows at least up to this value (extends when the data goes higher). */
  axisSoftMax?: number
}

export type ValueMapping =
  | { type: 'value'; value: string; text?: LocalText; color?: string }
  | { type: 'range'; from?: number; to?: number; text?: LocalText; color?: string }

/** A criteria node of the list API, where a comparison may take its value from a dashboard variable: {"field","op","param":"name"}
 * (and `this` = the context object of a context dashboard). The server substitutes variables before validation. */
export type DashCriteria = Criteria | { field: string; op: string; param: string } | { and: DashCriteria[] } | { or: DashCriteria[] } | { not: DashCriteria }
