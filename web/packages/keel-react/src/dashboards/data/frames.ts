// Shaping query results (column frames) for widgets: time series, categories, reductions, rows and CSV.

import type { DashboardWidget } from '../model/doc'
import type { DataFrame, FrameField, QueryResult } from '../model/wire'

export type FrameValue = number | string | boolean | null

/** One numeric series over time (a value field of a time frame). */
export interface TimeSeries {
  /** Unique within the widget: `${ref}/${field name}`, plus `|${series}` for split series (see seriesKey). */
  key: string
  ref: string
  field: FrameField
  /** Epoch ms, ascending. */
  times: readonly number[]
  values: readonly (number | null)[]
}

export type OkResult = Extract<QueryResult, { status: 'ok' }>

/** Results of the widget's visible (not hidden) queries, in query order. */
export const visibleResults = (widget: DashboardWidget, results: readonly QueryResult[] | undefined): QueryResult[] => {
  if (!results) return []
  const hidden = new Set((widget.queries ?? []).filter((q) => q.hidden).map((q) => q.ref))
  return results.filter((r) => !hidden.has(r.ref))
}

export const okResults = (results: readonly QueryResult[]): OkResult[] => results.filter((r): r is OkResult => r.status === 'ok')

/** The time field of a time-series frame (fields[0]); latest-value frames carry "<series>.time" columns and are row frames. */
export const timeFieldOf = (frame: DataFrame): FrameField | undefined => (frame.fields[0]?.type === 'time' ? frame.fields[0] : undefined)

export const frameLength = (frame: DataFrame): number => frame.fields.reduce((n, f) => Math.max(n, f.values.length), 0)

const asNumber = (v: FrameValue | undefined): number | null => (typeof v === 'number' && Number.isFinite(v) ? v : typeof v === 'boolean' ? (v ? 1 : 0) : null)

/** The key of a field within a widget: split series share the field name, so the split key is part of it. */
export const seriesKey = (ref: string, f: Pick<FrameField, 'name' | 'series'>): string =>
  f.series === undefined || f.series === null ? `${ref}/${f.name}` : `${ref}/${f.name}|${f.series}`

/** The numeric series of time frames (fields[0] "time", one field per series); frames without a time field are skipped. */
export const timeSeriesOf = (results: readonly OkResult[]): TimeSeries[] => {
  const out: TimeSeries[] = []
  for (const r of results) {
    const time = timeFieldOf(r.frame)
    if (!time) continue
    const times = time.values.map((v) => (typeof v === 'number' ? v : typeof v === 'string' ? Date.parse(v) : NaN))
    for (const f of r.frame.fields) {
      if (f === time || (f.type !== 'number' && f.type !== 'boolean')) continue
      out.push({ key: seriesKey(r.ref, f), ref: r.ref, field: f, times, values: f.values.map(asNumber) })
    }
  }
  return out
}

/** Aligned columns for uPlot: [x (epoch ms), y1, y2, ...] over the union of all series' times (missing points = null). */
export const alignSeries = (series: readonly TimeSeries[]): { x: number[]; ys: (number | null)[][] } => {
  if (series.length === 0) return { x: [], ys: [] }
  const first = series[0]!
  const shared = series.every((s) => s.times === first.times || (s.times.length === first.times.length && s.times.every((t, i) => t === first.times[i])))
  if (shared) return { x: [...first.times], ys: series.map((s) => [...s.values]) }
  const all = new Set<number>()
  for (const s of series) for (const t of s.times) if (Number.isFinite(t)) all.add(t)
  const x = [...all].sort((a, b) => a - b)
  const index = new Map(x.map((t, i) => [t, i]))
  const ys = series.map((s) => {
    const col: (number | null)[] = new Array<number | null>(x.length).fill(null)
    s.times.forEach((t, i) => {
      const at = index.get(t)
      if (at !== undefined) col[at] = s.values[i] ?? null
    })
    return col
  })
  return { x, ys }
}

/** Cumulative sums for stacked charts (nulls count as 0 once a lower series has a value at that x). */
export const stackColumns = (ys: readonly (readonly (number | null)[])[]): (number | null)[][] => {
  const out: (number | null)[][] = []
  ys.forEach((col, s) => {
    const below = out[s - 1]
    out.push(col.map((v, i) => {
      const base = below?.[i] ?? null
      if (v === null) return base
      return (base ?? 0) + v
    }))
  })
  return out
}

export type ReduceCalc = 'last' | 'lastNotNull' | 'first' | 'min' | 'max' | 'mean' | 'sum' | 'count' | 'delta' | 'range'

/** Reduces a column to one number (nulls ignored; `last` = last non-null); null when there is no value. */
export const reduceValues = (values: readonly (number | null)[], calc: ReduceCalc): number | null => {
  const nums = values.filter((v): v is number => v !== null && Number.isFinite(v))
  if (calc === 'count') return nums.length
  if (nums.length === 0) return null
  switch (calc) {
    case 'first':
      return nums[0]!
    case 'last':
    case 'lastNotNull':
      return nums[nums.length - 1]!
    case 'min':
      return nums.reduce((a, b) => Math.min(a, b))
    case 'max':
      return nums.reduce((a, b) => Math.max(a, b))
    case 'sum':
      return nums.reduce((a, b) => a + b, 0)
    case 'mean':
      return nums.reduce((a, b) => a + b, 0) / nums.length
    case 'delta':
      return nums[nums.length - 1]! - nums[0]!
    case 'range':
      return nums.reduce((a, b) => Math.max(a, b)) - nums.reduce((a, b) => Math.min(a, b))
  }
}

/** One labelled number: a category of a group frame, a reduced series, or a latest-value row. */
export interface ValueItem {
  key: string
  label: string
  value: number | null
  ref: string
  field: FrameField
  /** The id / category behind the item (drill-down, cross-filter). */
  id?: FrameValue
  /** Field the category came from (cross-filter). */
  categoryField?: FrameField
  /** Sparkline values (time frames). */
  spark?: readonly (number | null)[]
}

/**
 * Widget values as labelled numbers. Time frames: each series reduced by `calc`. Row / group frames: one item per row and numeric
 * field, labelled by the first text / id field (the group key or object name); a single-row frame of totals yields one item per field.
 */
export const valueItems = (results: readonly OkResult[], calc: ReduceCalc = 'last'): ValueItem[] => {
  const items: ValueItem[] = []
  for (const r of results) {
    const frame = r.frame
    if (timeFieldOf(frame)) {
      for (const s of timeSeriesOf([r])) {
        items.push({ key: s.key, label: fieldLabel(s.field), value: reduceValues(s.values, calc), ref: r.ref, field: s.field, spark: s.values })
      }
      continue
    }
    const labelField = frame.fields.find((f) => f.type === 'string') ?? frame.fields.find((f) => f.type === 'id')
    const idField = frame.fields.find((f) => f.type === 'id')
    const numeric = frame.fields.filter((f) => f.type === 'number')
    const rows = frameLength(frame)
    for (let i = 0; i < rows; i++) {
      for (const f of numeric) {
        const category = labelField?.values[i]
        const label = labelField ? (category === null || category === undefined ? '' : String(category)) : fieldLabel(f)
        const multi = numeric.length > 1 && labelField
        items.push({
          key: `${r.ref}/${f.name}/${i}`,
          label: multi ? `${label} · ${fieldLabel(f)}` : label,
          value: asNumber(f.values[i] as FrameValue),
          ref: r.ref,
          field: f,
          id: (idField ?? labelField)?.values[i] ?? undefined,
          categoryField: labelField,
        })
      }
    }
  }
  return items
}

export const fieldLabel = (f: Pick<FrameField, 'caption' | 'name' | 'series'>): string =>
  f.caption ?? (f.series ? `${f.name} · ${f.series}` : f.name)

/** Rows of a frame (objects keyed by field name), for tables and CSV. */
export const frameRows = (frame: DataFrame): Record<string, FrameValue>[] => {
  const n = frameLength(frame)
  const rows: Record<string, FrameValue>[] = []
  for (let i = 0; i < n; i++) {
    const row: Record<string, FrameValue> = {}
    for (const f of frame.fields) row[f.name] = (f.values[i] ?? null) as FrameValue
    rows.push(row)
  }
  return rows
}

const csvCell = (v: FrameValue, type: FrameField['type']): string => {
  if (v === null || v === undefined) return ''
  const text = type === 'time' && typeof v === 'number' ? new Date(v).toISOString() : String(v)
  // Spreadsheet formula injection: a leading = + - @ is neutralised with a quote.
  const safe = /^[=+\-@\t\r]/.test(text) && typeof v !== 'number' ? `'${text}` : text
  return /[",\n\r;]/.test(safe) ? `"${safe.replace(/"/g, '""')}"` : safe
}

/** RFC 4180 CSV of a frame (header = captions; times as ISO instants). */
export const frameToCsv = (frame: DataFrame): string => {
  const header = frame.fields.map((f) => csvCell(fieldLabel(f), 'string')).join(',')
  const n = frameLength(frame)
  const lines = [header]
  for (let i = 0; i < n; i++) lines.push(frame.fields.map((f) => csvCell((f.values[i] ?? null) as FrameValue, f.type)).join(','))
  return lines.join('\r\n')
}

/** True when no visible ok frame has any row. */
export const isEmptyResult = (results: readonly OkResult[]): boolean => results.every((r) => frameLength(r.frame) === 0)
