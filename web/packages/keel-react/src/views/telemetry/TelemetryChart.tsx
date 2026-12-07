import { LineChart } from '@mantine/charts'
import { Paper, Text, useMantineTheme } from '@mantine/core'
import type { EntityMeta, Row } from '../../api/types'
import { memberByName } from '../../model'
import { t } from '../../i18n/i18n'
import { formatNumber } from '../../format'
import { currentFormatLocale, currentTimeZone } from '../../i18n/i18n'
import { chartColors, chartFontSize } from './chartColors'

const axisFormat = () =>
  new Intl.DateTimeFormat(currentFormatLocale(), { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', timeZone: currentTimeZone() })

/** First readable string member that is part of the storage order (e.g. Metric): the chart's series dimension. */
export const seriesMember = (entity: EntityMeta) =>
  (entity.orderBy ?? [])
    .map((name) => memberByName(entity, name))
    .find((m) => m && m.canRead && m.dataType === 'string')

/** First readable double/decimal member (e.g. Value): the plotted measure. */
export const valueMember = (entity: EntityMeta) =>
  entity.members.find((m) => m.canRead && (m.dataType === 'double' || m.dataType === 'decimal') && !m.isKey)

/**
 * Line chart of the grid's current page: one series per series-dimension value, averaged per timestamp. It shows the
 * page, not the whole range — the grouped stats cover the full range.
 */
export function TelemetryChart({ entity, rows, caption = 'current page' }: { entity: EntityMeta; rows: readonly Row[]; caption?: string }) {
  const palette = chartColors(useMantineTheme())
  const time = entity.time
  const measure = valueMember(entity)
  const dimension = seriesMember(entity)
  if (!time || !measure) return null
  const buckets = new Map<string, Record<string, { sum: number; n: number }>>()
  const seriesNames = new Set<string>()
  for (const row of rows) {
    const ts = row[time]
    const v = row[measure.name]
    if (typeof ts !== 'string' || typeof v !== 'number') continue
    const series = dimension ? String(row[dimension.name] ?? t('common.empty')) : measure.caption
    seriesNames.add(series)
    const bucket = buckets.get(ts) ?? {}
    const acc = bucket[series] ?? { sum: 0, n: 0 }
    acc.sum += v
    acc.n += 1
    bucket[series] = acc
    buckets.set(ts, bucket)
  }
  const data = [...buckets.entries()]
    .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
    .map(([ts, bucket]) => {
      const point: Record<string, string | number> = { time: axisFormat().format(new Date(ts)) }
      for (const [name, acc] of Object.entries(bucket)) point[name] = Math.round((acc.sum / acc.n) * 1000) / 1000
      return point
    })
  const series = [...seriesNames].sort().map((name, i) => ({ name, color: palette[i % palette.length] ?? 'var(--mantine-primary-color-filled)' }))
  return (
    <Paper withBorder p="xs" radius="sm" data-testid="keel-telemetry-chart" aria-label={t('telemetry.chartLabel', { measure: measure.caption, entity: caption })} role="figure">
      <Text fz={chartFontSize} fw={600} mb={4}>
        {t('telemetry.overTime', { measure: measure.caption, entity: caption, count: formatNumber(rows.length, 'int64') })}
      </Text>
      {data.length === 0 ? (
        <Text fz={chartFontSize}>{t('telemetry.noData')}</Text>
      ) : (
        <LineChart
          h={180}
          data={data}
          dataKey="time"
          series={series}
          curveType="linear"
          withDots={false}
          strokeWidth={1.5}
          withLegend
          legendProps={{ verticalAlign: 'top', height: 24 }}
          tickLine="none"
          gridAxis="xy"
          connectNulls
          xAxisProps={{ minTickGap: 40 }}
        />
      )}
    </Paper>
  )
}
