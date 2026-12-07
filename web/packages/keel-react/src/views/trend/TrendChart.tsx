import { Badge, Box, Group, Paper, Stack, Text, UnstyledButton, useMantineTheme } from '@mantine/core'
import { useState } from 'react'
import { Area, CartesianGrid, ComposedChart, Line, ReferenceArea, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { EntityMeta } from '../../api/types'
import type { SeriesResult, TrendChartMeta } from '../../api/trendTypes'
import { formatNumber } from '../../format'
import { chartColors, chartFontSize, chartNeutralColor } from '../telemetry/chartColors'
import { currentFormatLocale, t } from '../../i18n/i18n'
import { memberByName } from '../../model'
import { shortDate } from '../../calendar/siteTime'
import { activeIndex, axisFormatOptions, bucketRangeText, type TrendData, type TrendLine, type TrendRow } from './trendModel'
import { bucketLabel } from './zoneMode'

/** Series colors from the theme (primary first, `--keel-chart-N` overrides); the "others" series is neutral. */
const colorOf = (palette: readonly string[], line: TrendLine, index: number): string =>
  line.other ? chartNeutralColor : (palette[index % palette.length] ?? chartNeutralColor)

export interface TrendChartProps {
  entity: EntityMeta
  chart: TrendChartMeta
  result: SeriesResult
  data: TrendData
  height?: number
  /** A brush drag selected [from, to] bucket starts. */
  onZoom?: (a: number, b: number) => void
  /** Shown after the bucket range in the tooltip when the chart's zone is not the viewer's ("· Europe/Berlin"). */
  zoneSuffix?: string | null
}

/** Display name of a line: split key (or "Others") and, with several members, the member caption; with unit. */
export const lineName = (line: TrendLine, entity: EntityMeta, multiMember: boolean): string => {
  const member = memberByName(entity, line.member)
  const caption = member?.caption ?? line.member
  const key = line.other ? t('trend.others') : line.splitKey === null ? null : line.splitKey === '' ? t('trend.none') : line.splitKey
  const base = key === null ? caption : multiMember ? `${key} · ${caption}` : key
  return line.unit && (key === null || multiMember) ? `${base} (${line.unit})` : base
}

/**
 * The trend chart: one line per split key × member with gaps left open (null values break the line, empty buckets are shaded), an
 * optional min/max band, one Y axis per unit (at most two), legend toggles, a tooltip with the exact bucket range and readings, and
 * brush zoom (drag across the chart). Rendering stays light for 5000 points × several series: no dots, no animation.
 */
export function TrendChart({ entity, chart, result, data, height = 300, onZoom: zoomTo, zoneSuffix = null }: TrendChartProps) {
  const [hidden, setHidden] = useState<ReadonlySet<string>>(new Set())
  const [drag, setDrag] = useState<{ a: number; b: number } | null>(null)
  const palette = chartColors(useMantineTheme(), 12)
  const multiMember = chart.members.length > 1
  const lineType = chart.interpolation === 'step' ? 'stepAfter' : 'linear'
  const pointsOnly = chart.interpolation === 'none'
  const units = [...new Set(data.lines.map((l) => l.unit ?? ''))].slice(0, 2)
  const axisOf = (line: TrendLine) => (units.indexOf(line.unit ?? '') === 1 ? 'right' : 'left')
  const from = data.rows[0]?.t ?? Date.parse(result.from)
  const to = Date.parse(result.to)
  const locale = currentFormatLocale()
  // Cross-site business buckets (no single zone): one category per bucket, labelled by its production date / shift.
  const perSite = result.timeZone === null
  const labelled = perSite || !!result.dates || !!result.shifts
  const rows: TrendRow[] = labelled ? data.rows.map((r, i) => ({ ...r, i })) : data.rows
  const labelOf = (i: number) => bucketLabel(result, i, (date) => shortDate(date, locale))
  const onZoom = perSite ? undefined : zoomTo
  const tickFormat = new Intl.DateTimeFormat(locale, { ...axisFormatOptions(result.bucketMs, to - from), timeZone: result.timeZone ?? 'UTC' })
  const toggle = (key: string) =>
    setHidden((prev) => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  const rowAt = (index: unknown): TrendRow | undefined => {
    const i = activeIndex(index)
    return i === null ? undefined : rows[i]
  }

  return (
    <Stack gap={4}>
      <Box
        h={height}
        data-testid="keel-trend-chart"
        role="figure"
        aria-label={t('trend.label', { chart: chart.caption })}
        style={{ userSelect: 'none', cursor: onZoom ? 'crosshair' : undefined, fontSize: chartFontSize }}
      >
        <ResponsiveContainer width="100%" height="100%">
          <ComposedChart
            data={rows}
            margin={{ top: 8, right: 12, bottom: 0, left: 0 }}
            onMouseDown={(state) => {
              const row = rowAt(state.activeTooltipIndex)
              if (row && onZoom) setDrag({ a: row.t, b: row.t })
            }}
            onMouseMove={(state) => {
              const row = rowAt(state.activeTooltipIndex)
              if (drag && row) setDrag({ a: drag.a, b: row.t })
            }}
            onMouseUp={() => {
              if (drag && drag.a !== drag.b && onZoom) onZoom(drag.a, drag.b)
              setDrag(null)
            }}
            onMouseLeave={() => setDrag(null)}
          >
            <CartesianGrid stroke="var(--mantine-color-default-border)" strokeDasharray="3 3" />
            {perSite ? (
              <XAxis dataKey="i" type="number" domain={[0, Math.max(0, rows.length - 1)]} allowDecimals={false}
                tickFormatter={(v: number) => labelOf(v) ?? ''} minTickGap={48} stroke="var(--mantine-color-dimmed)" />
            ) : (
              <XAxis
                dataKey="t"
                type="number"
                scale="time"
                domain={[from, to]}
                tickFormatter={(v: number) => tickFormat.format(new Date(v))}
                minTickGap={48}
                stroke="var(--mantine-color-dimmed)"
              />
            )}
            <YAxis yAxisId="left" stroke="var(--mantine-color-dimmed)" width={56} unit={units[0] ? ` ${units[0]}` : undefined}
              tickFormatter={(v: number) => formatNumber(v, 'double')} />
            {units.length > 1 ? (
              <YAxis yAxisId="right" orientation="right" stroke="var(--mantine-color-dimmed)" width={56} unit={` ${units[1]}`}
                tickFormatter={(v: number) => formatNumber(v, 'double')} />
            ) : null}
            {(perSite ? [] : data.gaps).map(([g0, g1]) => (
              <ReferenceArea key={`gap${g0}`} yAxisId="left" x1={g0} x2={g1} fill="var(--mantine-color-gray-5)" fillOpacity={0.12} ifOverflow="hidden" />
            ))}
            {data.lines.map((line, i) =>
              line.band && !hidden.has(line.key) ? (
                <Area key={line.band} yAxisId={axisOf(line)} dataKey={line.band} stroke="none" fill={colorOf(palette, line, i)} fillOpacity={0.15}
                  isAnimationActive={false} connectNulls={false} activeDot={false} legendType="none" type="linear" />
              ) : null,
            )}
            {data.lines.map((line, i) =>
              hidden.has(line.key) ? null : (
                <Line key={line.key} yAxisId={axisOf(line)} dataKey={line.key} name={lineName(line, entity, multiMember)} stroke={colorOf(palette, line, i)}
                  strokeWidth={pointsOnly ? 0 : 1.5} dot={pointsOnly ? { r: 1.5, fill: colorOf(palette, line, i) } : false} isAnimationActive={false}
                  connectNulls={false} type={lineType} />
              ),
            )}
            {drag && drag.a !== drag.b ? (
              <ReferenceArea yAxisId="left" x1={Math.min(drag.a, drag.b)} x2={Math.max(drag.a, drag.b)} fill="var(--mantine-primary-color-filled)" fillOpacity={0.15} />
            ) : null}
            <Tooltip
              isAnimationActive={false}
              content={({ active, payload }) => {
                const row = active ? (payload?.[0]?.payload as TrendRow | undefined) : undefined
                const label = row && typeof row.i === 'number' ? labelOf(row.i) : null
                return row ? <TrendTooltip row={row} result={result} entity={entity} lines={data.lines} hidden={hidden} multiMember={multiMember}
                  label={label} suffix={zoneSuffix} /> : null
              }}
            />
          </ComposedChart>
        </ResponsiveContainer>
      </Box>
      <Group gap={6} wrap="wrap" data-testid="keel-trend-legend">
        {data.lines.map((line, i) => {
          const name = lineName(line, entity, multiMember)
          const off = hidden.has(line.key)
          return (
            <UnstyledButton key={line.key} onClick={() => toggle(line.key)} aria-pressed={!off} aria-label={t('trend.legend', { series: name })}
              data-testid={`keel-trend-legend-${i}`}>
              <Badge variant={off ? 'outline' : 'light'} color={off ? 'gray' : undefined} styles={{ root: { textTransform: 'none', opacity: off ? 0.6 : 1 } }}
                leftSection={<Box w={10} h={3} style={{ background: colorOf(palette, line, i), borderRadius: 2 }} />}>
                {name}
              </Badge>
            </UnstyledButton>
          )
        })}
      </Group>
    </Stack>
  )
}

function TrendTooltip({ row, result, entity, lines, hidden, multiMember, label, suffix }: {
  row: TrendRow
  result: SeriesResult
  entity: EntityMeta
  lines: readonly TrendLine[]
  hidden: ReadonlySet<string>
  multiMember: boolean
  /** The bucket's production date / shift label (business buckets). */
  label: string | null
  suffix: string | null
}) {
  const visible = lines.filter((l) => !hidden.has(l.key)).slice(0, 12)
  const zone = result.timeZone
  const range = zone === null ? null : bucketRangeText(row.t, row.end, zone, currentFormatLocale(), result.calendar)
  return (
    <Paper withBorder shadow="sm" p={6} radius="sm" data-testid="keel-trend-tooltip">
      <Text fz="xs" fw={600}>
        {[label, range].filter(Boolean).join(' · ')}{suffix ? ` ${suffix}` : ''}
      </Text>
      {visible.map((line) => {
        const v = row[line.key]
        const band = line.band ? row[line.band] : null
        const count = row[`g${line.group}_count`]
        return (
          <Text fz="xs" key={line.key}>
            {lineName(line, entity, multiMember)}:{' '}
            {typeof v === 'number' ? (
              <>
                <b>{formatNumber(v, 'double')}{line.unit ? ` ${line.unit}` : ''}</b>
                {Array.isArray(band) ? ` (${t('trend.band')} ${formatNumber(band[0], 'double')}–${formatNumber(band[1], 'double')})` : ''}
                {typeof count === 'number' ? ` · ${t('trend.readings', { count: formatNumber(count, 'int64') })}` : ''}
              </>
            ) : (
              <i>{t('trend.gap')}</i>
            )}
          </Text>
        )
      })}
    </Paper>
  )
}
