import type { SeriesMeta } from '../../api/seriesTypes'
import type { SeriesResult, TrendChartMeta } from '../../api/trendTypes'
import { seriesLabel } from '../../api/trendTypes'
import type { EntityMeta, MemberMeta } from '../../api/types'
import { formatNumber } from '../../format'
import { unitLabel } from '../../unitConversion'

/**
 * The entity as the trend components see it for its time-series properties: one readable `double` member per series (caption, unit),
 * so the trend chart's units, axes and legend work unchanged. Never used for data reads or writes.
 */
export const seriesEntity = (entity: EntityMeta, series: readonly SeriesMeta[]): EntityMeta => ({
  ...entity,
  members: series.map((s, order): MemberMeta => ({
    id: `series:${s.name}`, name: s.name, caption: s.caption, dataType: 'double', order, required: false, nullable: true,
    filterable: false, sortable: false, groupable: false, canRead: true, canWrite: false, canCreate: false, readOnly: true,
    ...(s.unit ? { unit: s.unit } : {}),
  })),
})

/** The chart of one series: its default aggregation, the min–max band for linear averages, its interpolation and default range. */
export const seriesChart = (s: SeriesMeta): TrendChartMeta => ({
  name: s.name, caption: s.caption, members: [s.name], aggregate: s.aggregate,
  envelope: s.interpolation === 'linear', splitBy: null, scope: null, scopeEntity: null, defaultRange: s.defaultRange,
  interpolation: s.interpolation,
})

/** The values of one series (its default aggregation) in a result, one per bucket; `null` is a gap. */
export const seriesValues = (result: SeriesResult | undefined, s: SeriesMeta): (number | null)[] =>
  result?.series[0]?.values[seriesLabel({ field: s.name, fn: s.aggregate })] ?? []

/** The newest non-empty bucket of a series in a result (the latest value of a rollup, which `/series/latest` does not answer). */
export const lastBucket = (result: SeriesResult | undefined, s: SeriesMeta): { value: number; time: number } | null => {
  const values = seriesValues(result, s)
  for (let i = values.length - 1; i >= 0; i--) {
    const v = values[i]
    if (v !== null && v !== undefined) return { value: v, time: result?.times[i] ?? 0 }
  }
  return null
}

/** A value with its unit, formatted for the current locale (`—` without a value). */
export const formatSeriesValue = (value: number | null | undefined, unit: string | null): string =>
  value === null || value === undefined ? '—' : `${formatNumber(value, 'double', Math.abs(value) >= 100 ? 1 : 2)}${unit ? ` ${unitLabel(unit)}` : ''}`

/** SVG path of a sparkline in a `width × height` box (gaps split it into segments; `step` holds each value); empty without values. */
export const sparkPath = (values: readonly (number | null)[], width: number, height: number, step = false): string => {
  const known = values.filter((v): v is number => v !== null)
  if (known.length === 0) return ''
  const min = Math.min(...known)
  const max = Math.max(...known)
  const span = max - min || 1
  const x = (i: number) => (values.length <= 1 ? 0 : (i / (values.length - 1)) * width)
  const y = (v: number) => height - ((v - min) / span) * (height - 2) - 1
  let d = ''
  let open = false
  values.forEach((v, i) => {
    if (v === null) {
      open = false
      return
    }
    const px = x(i).toFixed(1)
    const py = y(v).toFixed(1)
    if (!open) d += `M${px} ${py}`
    else d += step ? `H${px}V${py}` : `L${px} ${py}`
    open = true
  })
  return d
}
