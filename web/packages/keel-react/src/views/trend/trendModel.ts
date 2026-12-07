import type { EntityMeta, MemberMeta } from '../../api/types'
import type { SeriesData, SeriesResult, SeriesSpec, TrendChartMeta } from '../../api/trendTypes'
import { seriesLabel } from '../../api/trendTypes'
import { memberByName } from '../../model'

/** Range presets of trend charts (the server's `TrendChartDescriptor.RangePresets`). */
export const TREND_PRESETS: readonly { id: string; ms: number }[] = [
  { id: '15m', ms: 15 * 60_000 },
  { id: '1h', ms: 3_600_000 },
  { id: '24h', ms: 86_400_000 },
  { id: '7d', ms: 7 * 86_400_000 },
  { id: '30d', ms: 30 * 86_400_000 },
]

/** The visible window: a relative preset (re-anchored to "now" by refresh and live mode) or a fixed range (custom, zoomed, panned). */
export interface TrendWindow {
  preset: string | null
  from: number
  to: number
}

const presetMs = (id: string): number => (TREND_PRESETS.find((p) => p.id === id) ?? TREND_PRESETS[2]!).ms

/** The window of a preset ending now (rounded up to the minute, so the query stays stable within a minute). */
export const presetWindow = (preset: string, now: number = Date.now()): TrendWindow => {
  const to = Math.ceil(now / 60_000) * 60_000
  return { preset, from: to - presetMs(preset), to }
}

/** The initial preset: the `telemetry.defaultRange` setting ("last24h"), else the chart's own default. */
export const initialPreset = (setting: string, chart: TrendChartMeta | null): string => {
  const fromSetting = setting.startsWith('last') ? setting.slice(4) : null
  if (fromSetting && TREND_PRESETS.some((p) => p.id === fromSetting)) return fromSetting
  return chart && TREND_PRESETS.some((p) => p.id === chart.defaultRange) ? chart.defaultRange : '24h'
}

/** Half a window earlier (-1) or later (+1); never past now. The result is a fixed window. */
export const panWindow = (w: TrendWindow, direction: -1 | 1, now: number = Date.now()): TrendWindow => {
  const width = w.to - w.from
  const end = Math.ceil(now / 60_000) * 60_000
  const to = Math.min(w.to + (direction * width) / 2, end)
  return { preset: null, from: to - width, to }
}

/** The window selected by a brush drag between two bucket starts (inclusive of the last bucket); at least one minute. */
export const zoomWindow = (a: number, b: number, bucketMs: number): TrendWindow | null => {
  const from = Math.min(a, b)
  const to = Math.max(a, b) + bucketMs
  return to - from >= 60_000 ? { preset: null, from, to } : null
}

/** A chart for telemetry entities without `[TrendChart]`: the readable numeric members, split by the first storage-order string member. */
export const fallbackChart = (entity: EntityMeta): TrendChartMeta | null => {
  const members = entity.members.filter((m) => m.canRead && !m.isKey && !m.reference && isMeasure(m)).map((m) => m.name)
  if (members.length === 0) return null
  const split = (entity.orderBy ?? []).map((n) => memberByName(entity, n)).find((m) => m && m.canRead && m.dataType === 'string')
  return {
    name: 'default', caption: entity.caption, members: members.slice(0, 4), aggregate: 'avg', envelope: true,
    splitBy: split ? split.name : null, scope: null, scopeEntity: null, defaultRange: '24h',
  }
}

const isMeasure = (m: MemberMeta): boolean => m.dataType === 'double' || m.dataType === 'decimal' || m.dataType === 'int32' || m.dataType === 'int64'

/** The charts of a telemetry entity, else the fallback chart. */
export const chartsOf = (entity: EntityMeta): TrendChartMeta[] => {
  if (entity.trendCharts && entity.trendCharts.length > 0) return entity.trendCharts
  const fallback = fallbackChart(entity)
  return fallback ? [fallback] : []
}

/** The envelope applies to value aggregates (a min/max band around a count or a sum is meaningless). */
export const hasEnvelope = (chart: TrendChartMeta): boolean => chart.envelope && (chart.aggregate === 'avg' || chart.aggregate === 'last')

/** Requested series: the chart's aggregate per member, plus min and max when the envelope is drawn. */
export const chartSpecs = (chart: TrendChartMeta): SeriesSpec[] => {
  const specs: SeriesSpec[] = []
  for (const field of chart.members) {
    specs.push({ field, fn: chart.aggregate })
    if (hasEnvelope(chart)) specs.push({ field, fn: 'min' }, { field, fn: 'max' })
  }
  return specs
}

/** One drawn line: a split group × a member. `band` is the key of its [min, max] envelope (null: none). */
export interface TrendLine {
  key: string
  band: string | null
  group: number
  member: string
  /** The split key's display text (null without a split), `other` for the "others" series. */
  splitKey: string | null
  other: boolean
  unit: string | null
}

/** A chart row: bucket start `t`, bucket end `end`, line values (null = gap) and envelopes ([min, max] or null), counts per group. */
export type TrendRow = Record<string, number | null | [number, number]> & { t: number; end: number }

export interface TrendData {
  rows: TrendRow[]
  lines: TrendLine[]
  /** Buckets in which no group has a reading, merged into ranges [start, end) (at most `maxGaps`). */
  gaps: [number, number][]
  empty: boolean
}

const keyText = (s: SeriesData): string | null =>
  s.other ? null : s.key === undefined ? null : s.key === null ? '' : String(s.key)

/** The end of bucket `i`: the next bucket start, else the end of the range. */
export const bucketEnd = (result: SeriesResult, i: number): number => result.times[i + 1] ?? Date.parse(result.to)

/** Shapes a series result for the chart: dense rows over the bucket grid, gaps as null (never interpolated). */
export const shapeTrend = (result: SeriesResult, chart: TrendChartMeta, entity: EntityMeta, maxGaps = 200): TrendData => {
  const band = hasEnvelope(chart)
  const lines: TrendLine[] = []
  result.series.forEach((s, g) => {
    for (const member of chart.members) {
      lines.push({
        key: `g${g}_${member}`, band: band ? `g${g}_${member}_band` : null, group: g, member,
        splitKey: keyText(s), other: !!s.other, unit: memberByName(entity, member)?.unit ?? null,
      })
    }
  })
  const rows: TrendRow[] = result.times.map((t, i) => {
    const row = { t, end: bucketEnd(result, i) } as TrendRow
    for (const line of lines) {
      const s = result.series[line.group]
      const value = s?.values[seriesLabel({ field: line.member, fn: chart.aggregate })]?.[i] ?? null
      row[line.key] = value
      row[`g${line.group}_count`] = s?.count[i] ?? 0
      if (line.band) {
        const min = s?.values[seriesLabel({ field: line.member, fn: 'min' })]?.[i] ?? null
        const max = s?.values[seriesLabel({ field: line.member, fn: 'max' })]?.[i] ?? null
        row[line.band] = min === null || max === null ? null : [min, max]
      }
    }
    return row
  })
  const gaps: [number, number][] = []
  let empty = true
  rows.forEach((row, i) => {
    const any = result.series.some((s) => (s.count[i] ?? 0) > 0)
    if (any) {
      empty = false
      return
    }
    const last = gaps[gaps.length - 1]
    if (last && last[1] === row.t) last[1] = row.end
    else if (gaps.length < maxGaps) gaps.push([row.t, row.end])
  })
  return { rows, lines, gaps, empty }
}

const csvCell = (v: string): string => (/[",\r\n]/.test(v) ? `"${v.replace(/"/g, '""')}"` : v)

/**
 * CSV of a series result: one row per (split key, bucket) with the bucket start and end (ISO, UTC), the split key, the row count and
 * every requested aggregate. Gaps are empty cells. Formula-like keys are prefixed with `'` (CSV injection).
 */
export const trendCsv = (result: SeriesResult, specs: readonly SeriesSpec[]): string => {
  const labels = specs.map(seriesLabel).filter((l, i, all) => all.indexOf(l) === i)
  const splitBy = result.splitBy
  const split = splitBy !== null
  const header = ['bucketStart', 'bucketEnd', ...(splitBy !== null ? [splitBy] : []), 'count', ...labels]
  const lines = [header.map(csvCell).join(',')]
  for (const s of result.series) {
    const key = s.other ? '(others)' : s.key === undefined || s.key === null ? '' : String(s.key)
    const safeKey = /^[=+\-@\t\r]/.test(key) ? `'${key}` : key
    result.times.forEach((t, i) => {
      const values = labels.map((l) => {
        const v = s.values[l]?.[i]
        return v === null || v === undefined ? '' : String(v)
      })
      const cells = [new Date(t).toISOString(), new Date(bucketEnd(result, i)).toISOString(), ...(split ? [safeKey] : []), String(s.count[i] ?? 0), ...values]
      lines.push(cells.map(csvCell).join(','))
    })
  }
  return lines.join('\r\n') + '\r\n'
}

/** The browser's IANA zone (the user's `currentTimeZone()` wins). */
export const browserTimeZone = (): string => {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
  } catch {
    return 'UTC'
  }
}

/** Axis label format for a bucket width: times for sub-day buckets, dates for day buckets. */
export const axisFormatOptions = (bucketMs: number, spanMs: number): Intl.DateTimeFormatOptions =>
  bucketMs >= 86_400_000 || spanMs > 3 * 86_400_000
    ? { month: 'short', day: 'numeric', ...(bucketMs < 86_400_000 ? { hour: '2-digit', minute: '2-digit' } : {}) }
    : bucketMs < 60_000
      ? { hour: '2-digit', minute: '2-digit', second: '2-digit' }
      : { hour: '2-digit', minute: '2-digit' }

/** "Dec 6, 10:00 – 11:00" in `timeZone`: the exact range a bucket covers (end exclusive). */
export const bucketRangeText = (start: number, end: number, timeZone: string, locale: string, calendar: boolean): string => {
  const opts: Intl.DateTimeFormatOptions = calendar
    ? { year: 'numeric', month: 'short', day: 'numeric', timeZone }
    : { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', second: end - start < 60_000 ? '2-digit' : undefined, timeZone }
  const fmt = new Intl.DateTimeFormat(locale, opts)
  if (calendar) return fmt.format(new Date(start))
  const sameDay = new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit', timeZone })
  const endText = sameDay.format(new Date(start)) === sameDay.format(new Date(end - 1))
    ? new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit', second: opts.second, timeZone }).format(new Date(end))
    : fmt.format(new Date(end))
  return `${fmt.format(new Date(start))} – ${endText}`
}

/** The row index of a Recharts mouse event: Recharts 3 reports `activeTooltipIndex` as a string ("12"), older versions as a number. */
export const activeIndex = (index: unknown): number | null => {
  if (typeof index === 'number') return Number.isInteger(index) && index >= 0 ? index : null
  return typeof index === 'string' && /^\d+$/.test(index) ? Number(index) : null
}
