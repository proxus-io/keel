// Typed options of the built-in widgets (DashboardWidget.options) with their documented defaults. The server validates options
// loosely (a JSON object); the renderer reads them through optionsOf, which fills defaults and ignores unknown or mistyped values.

import type { DashboardWidget } from '../model/doc'
import type { ReduceCalc } from '../data/frames'

export type LegendCalc = 'last' | 'min' | 'max' | 'mean'

export interface TimeseriesOptions {
  /** Series drawing (default line). */
  style: 'line' | 'area' | 'bars' | 'points'
  /** Stack series on top of each other (default false). */
  stacked: boolean
  /** Line interpolation (default linear). */
  interpolation: 'linear' | 'smooth' | 'step'
  /** Line width in px (default 2). */
  lineWidth: number
  /** Area fill opacity 0–100 (default 25; areas and stacks). */
  fillOpacity: number
  /** Data point markers (default auto = when few points). */
  showPoints: 'auto' | 'always' | 'never'
  /** Legend: list (default), table, or hidden; placement bottom (default) or right; calcs shown per series (table: default last, min, max, mean). */
  legend: { mode: 'list' | 'table' | 'hidden'; placement: 'bottom' | 'right'; calcs: LegendCalc[] }
  /** Tooltip: all series (default), the closest one, or none. */
  tooltip: 'all' | 'single' | 'hidden'
  /** Y axes: one per unit (default auto; first left, others right) or one shared axis. Fields may override with axisPlacement. */
  axis: 'auto' | 'single'
}

export interface StatOptions {
  /** How each series is reduced to one value (default last). */
  reduce: ReduceCalc
  /** Threshold color on the value (default), on the tile background, or none. */
  colorMode: 'value' | 'background' | 'none'
  /** Sparkline under the value (default area, when the data is a time series). */
  graph: 'area' | 'none'
  /** Change vs the previous period when the query compares (default true). */
  showDelta: boolean
  /** Falling values are good (green ▼), e.g. scrap or downtime (default false). */
  deltaInverted: boolean
  /** Text: value (default), name and value, or name only. */
  textMode: 'value' | 'valueAndName' | 'name'
}

export interface GaugeOptions {
  reduce: ReduceCalc
  /** Threshold arcs outside the value arc (default true). */
  showThresholdArcs: boolean
  /** Tick labels on the dial (default false). */
  showTicks: boolean
}

export interface BarGaugeOptions {
  reduce: ReduceCalc
  /** basic (default): one color; gradient: threshold colors along the bar; lcd: lit segments. */
  mode: 'basic' | 'gradient' | 'lcd'
  /** Bars grow horizontally (default) or vertically. */
  orientation: 'horizontal' | 'vertical'
  /** Show the unfilled track (default true). */
  showUnfilled: boolean
  /** Sort bars by value (default none). */
  sort: 'none' | 'asc' | 'desc'
}

export interface StateOptions {
  reduce: ReduceCalc
  /** Tile columns (default 0 = auto fit). */
  columns: number
  /** Shown in each lamp: mapped text and name (default), text only. */
  textMode: 'valueAndName' | 'value'
}

export interface StateTimelineOptions {
  /** Merge consecutive equal states into one band (default true). */
  mergeValues: boolean
  /** Write the state text into wide enough bands (default true). */
  showValues: boolean
  /** Band height as a share of the row (default 0.8). */
  rowHeight: number
}

export interface BarOptions {
  orientation: 'vertical' | 'horizontal'
  /** Only the N largest categories (0 = all; default 0). */
  top: number
  /** With `top`: the remaining categories summed as "Others" (default true) or left out. */
  others: boolean
  /** Stack the fields / series of a category (default false). */
  stacked: boolean
  /** Value labels on the bars (default false). */
  showValues: boolean
  /** Category order (default none = as returned). */
  sort: 'none' | 'asc' | 'desc'
}

export interface PieOptions {
  /** Donut with the total in the middle (default true). */
  donut: boolean
  /** Legend position (default right). */
  legend: 'right' | 'bottom' | 'hidden'
  /** Slice labels (default percent). */
  labels: 'none' | 'percent' | 'value' | 'name'
  /** Largest N slices, the rest as "Others" (default 8). */
  top: number
}

export interface TableOptions {
  /** Columns (field names) in order; empty = every field (default). */
  columns: string[]
  /** Threshold / mapping colors on cells: text (default), background, or none. */
  cellColoring: 'text' | 'background' | 'none'
  /** Sparkline column when the table lists time series (one row per series, with last / min / max / mean; default true). */
  sparkline: boolean
  /** Column header row (default true). */
  showHeader: boolean
}

export interface ListOptions {
  /** Entity of the list (required). */
  entity: string
  /** Named list view (its columns); default the entity's default view. */
  view: string | null
  /** Rows shown (default 10). */
  take: number
}

export interface AlarmsOptions {
  /** Hide the object column (default false). */
  compact: boolean
}

export interface MarkdownOptions {
  /** Markdown source (safe subset); `${var}` is replaced with the variable's values. */
  content: string
}

export interface ImageOptions {
  /** https URL or an app-relative path. */
  url: string
  fit: 'contain' | 'cover' | 'fill'
  alt: string
}

export interface LinksOptions {
  /** Buttons (default) or a vertical list. */
  variant: 'buttons' | 'list'
}

export interface ClockOptions {
  /** viewer (default), tenant, utc or an IANA zone. */
  zone: string
  /** With an object (entity + id): its business zone, current shift and production day. */
  entity: string | null
  id: string | null
  showSeconds: boolean
  showDate: boolean
}

export interface WidgetOptionsMap {
  timeseries: TimeseriesOptions
  stat: StatOptions
  gauge: GaugeOptions
  bargauge: BarGaugeOptions
  state: StateOptions
  statetimeline: StateTimelineOptions
  bar: BarOptions
  pie: PieOptions
  table: TableOptions
  list: ListOptions
  alarms: AlarmsOptions
  markdown: MarkdownOptions
  image: ImageOptions
  links: LinksOptions
  clock: ClockOptions
}

export const WIDGET_DEFAULTS: { [K in keyof WidgetOptionsMap]: WidgetOptionsMap[K] } = {
  timeseries: {
    style: 'line', stacked: false, interpolation: 'linear', lineWidth: 2, fillOpacity: 25, showPoints: 'auto',
    legend: { mode: 'list', placement: 'bottom', calcs: [] }, tooltip: 'all', axis: 'auto',
  },
  stat: { reduce: 'last', colorMode: 'value', graph: 'area', showDelta: true, deltaInverted: false, textMode: 'value' },
  gauge: { reduce: 'last', showThresholdArcs: true, showTicks: false },
  bargauge: { reduce: 'last', mode: 'gradient', orientation: 'horizontal', showUnfilled: true, sort: 'none' },
  state: { reduce: 'last', columns: 0, textMode: 'valueAndName' },
  statetimeline: { mergeValues: true, showValues: true, rowHeight: 0.8 },
  bar: { orientation: 'vertical', top: 0, others: true, stacked: false, showValues: false, sort: 'none' },
  pie: { donut: true, legend: 'right', labels: 'percent', top: 8 },
  table: { columns: [], cellColoring: 'text', sparkline: true, showHeader: true },
  list: { entity: '', view: null, take: 10 },
  alarms: { compact: false },
  markdown: { content: '' },
  image: { url: '', fit: 'contain', alt: '' },
  links: { variant: 'buttons' },
  clock: { zone: 'viewer', entity: null, id: null, showSeconds: true, showDate: true },
}

const sameKind = (a: unknown, b: unknown): boolean =>
  Array.isArray(a) ? Array.isArray(b) : a === null ? b === null || typeof b === 'string' : typeof a === typeof b || (b === null && typeof a === 'string')

/** Deep-fills defaults: values of the wrong JSON kind fall back to the default (one level of nested objects). */
const fill = <T>(defaults: T, given: unknown): T => {
  if (!given || typeof given !== 'object' || Array.isArray(given)) return defaults
  const out: Record<string, unknown> = { ...(defaults as Record<string, unknown>) }
  for (const [k, d] of Object.entries(defaults as Record<string, unknown>)) {
    const v = (given as Record<string, unknown>)[k]
    if (v === undefined) continue
    if (d && typeof d === 'object' && !Array.isArray(d)) out[k] = fill(d, v)
    else if (sameKind(d, v)) out[k] = v
  }
  return out as T
}

/** The options of a widget with defaults applied. */
export const optionsOf = <K extends keyof WidgetOptionsMap>(type: K, widget: Pick<DashboardWidget, 'options'>): WidgetOptionsMap[K] =>
  fill(WIDGET_DEFAULTS[type], widget.options)
