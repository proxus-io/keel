import { Anchor, Badge, Group, Loader, Stack, Table, Text, useMantineTheme } from '@mantine/core'
import { IconArrowDownRight, IconArrowUpRight } from '@tabler/icons-react'
import { Link } from '@tanstack/react-router'
import { Bar, BarChart, CartesianGrid, Cell, Legend, Line, LineChart, Pie, PieChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { ChartWidgetMeta, KpiWidgetMeta, ListWidgetMeta, TextWidgetMeta, TrendWidgetMeta } from '../../api/dashboardTypes'
import { useGroups, useInfiniteRows } from '../../api/hooks'
import type { EntityMeta, Row } from '../../api/types'
import { formatGroupKey, formatNumber } from '../../format'
import { currentFormatLocale, currentTimeZone, t } from '../../i18n/i18n'
import { countField, findListView, listColumns, memberByName } from '../../model'
import { paths } from '../../shell/paths'
import { ProblemAlert } from '../common/ProblemAlert'
import { CellValue } from '../list/columns'
import { chartColors, chartFontSize } from '../telemetry/chartColors'
import { TrendView } from '../trend/TrendView'
import { aggregateValue, changeOf, chartPoints, chartRequest, kpiRequests, listRequest, widgetAggregate, withZoneMode } from './dashboardModel'
import type { ZoneMode } from '../../api/calendarTypes'
import { SafeMarkdown } from './SafeMarkdown'

const Busy = () => (
  <Group justify="center" p="md">
    <Loader size="sm" aria-label={t('common.loading')} />
  </Group>
)

/** Number format of an aggregate: counts as integers, others in the member's type (avg as a decimal). */
const valueText = (entity: EntityMeta, value: number | null, fn: string, member?: string): string => {
  if (value === null) return '–'
  if (fn === 'count') return formatNumber(value, 'int64')
  const m = member ? memberByName(entity, member) : undefined
  if (fn === 'avg' || !m) return new Intl.NumberFormat(currentFormatLocale(), { maximumFractionDigits: 2 }).format(value)
  return formatNumber(value, m.dataType, m.scale)
}

/** Short axis ticks (12K, 1.2M) so large sums fit the axis. */
const compact = (value: number): string => new Intl.NumberFormat(currentFormatLocale(), { notation: 'compact', maximumFractionDigits: 1 }).format(value)

/** Tooltip box in the theme's surface colors (light and dark). */
const tooltipStyle = {
  contentStyle: { background: 'var(--mantine-color-body)', border: '1px solid var(--mantine-color-default-border)', fontSize: chartFontSize },
  labelStyle: { color: 'var(--mantine-color-text)' },
  itemStyle: { color: 'var(--mantine-color-text)' },
}

/** "Previous 30 days: 12" / "Last week: 12". */
const previousText = (compare: NonNullable<KpiWidgetMeta['compare']>, value: string): string =>
  compare.period ? t(`dashboard.previous.${compare.period}`, { value }) : t('dashboard.previous', { days: compare.days ?? 1, value })

/** A KPI: one aggregate (count / sum / avg / min / max) with an optional change against the previous period. */
/** `zoneMode` (dashboards over entities with a business zone): which zone cuts the widget's relative periods (see {@link withZoneMode}). */
export function KpiWidget({ entity, widget, now, zoneMode }: { entity: EntityMeta; widget: KpiWidgetMeta; now: number; zoneMode?: ZoneMode }) {
  const { current, previous } = kpiRequests(entity, widget, now, currentTimeZone() ?? Intl.DateTimeFormat().resolvedOptions().timeZone, zoneMode)
  const spec = widgetAggregate(widget)
  const a = useGroups(entity, current)
  const b = useGroups(entity, previous ?? current, previous !== null)
  if (a.isPending) return <Busy />
  if (a.isError) return <ProblemAlert error={a.error} title={t('dashboard.loadFailed')} onRetry={() => void a.refetch()} />
  const value = aggregateValue(a.data.groups?.[0], spec)
  const before = previous && b.data ? aggregateValue(b.data.groups?.[0], spec) : null
  const change = changeOf(value, before)
  const compare = widget.compare
  return (
    <Stack gap={4} data-testid="keel-dashboard-kpi">
      <Text fz={32} fw={700} lh={1.1} data-testid="keel-dashboard-kpi-value">{valueText(entity, value, widget.aggregate, widget.member)}</Text>
      {compare && change !== null ? (
        <Group gap={6}>
          <Badge variant="light" color={change >= 0 ? 'teal' : 'red'}
            leftSection={change >= 0 ? <IconArrowUpRight size={12} /> : <IconArrowDownRight size={12} />}>
            {new Intl.NumberFormat(currentFormatLocale(), { style: 'percent', maximumFractionDigits: 1, signDisplay: 'always' }).format(change)}
          </Badge>
          <Text fz="xs" c="dimmed">{previousText(compare, valueText(entity, before, widget.aggregate, widget.member))}</Text>
        </Group>
      ) : compare && before !== null ? (
        <Text fz="xs" c="dimmed">{previousText(compare, valueText(entity, before, widget.aggregate, widget.member))}</Text>
      ) : null}
    </Stack>
  )
}

/** A bar / line / pie / donut chart of groups (largest first; the rest summed as "Others"), in the theme's chart colors. */
export function ChartWidget({ entity, widget, zoneMode }: { entity: EntityMeta; widget: ChartWidgetMeta; zoneMode?: ZoneMode }) {
  const palette = chartColors(useMantineTheme(), 12)
  const groups = useGroups(entity, withZoneMode(chartRequest(widget), zoneMode))
  if (groups.isPending) return <Busy />
  if (groups.isError) return <ProblemAlert error={groups.error} title={t('dashboard.loadFailed')} onRetry={() => void groups.refetch()} />
  const spec = widgetAggregate(widget)
  const member = memberByName(entity, widget.groupBy)
  const points = chartPoints(groups.data.groups ?? [], spec, widget.top,
    (key) => formatGroupKey(key ?? null, member?.dataType ?? 'string', member), t('dashboard.others'))
  if (points.length === 0) return <Text c="dimmed" fz="sm" ta="center" p="md">{t('dashboard.noData')}</Text>
  const format = (v: number) => valueText(entity, v, widget.aggregate, widget.member)
  const tick = { fontSize: chartFontSize, fill: 'var(--mantine-color-dimmed)' }
  return (
    <div style={{ width: '100%', height: 240 }} data-testid="keel-dashboard-chart" data-chart={widget.chart} role="img" aria-label={widget.caption}>
      <ResponsiveContainer>
        {widget.chart === 'pie' || widget.chart === 'donut' ? (
          <PieChart>
            <Pie data={points} dataKey="value" nameKey="label" innerRadius={widget.chart === 'donut' ? '55%' : 0} outerRadius="80%" isAnimationActive={false}>
              {points.map((p, i) => <Cell key={p.key} fill={palette[i % palette.length]} stroke="var(--mantine-color-body)" />)}
            </Pie>
            <Legend verticalAlign="bottom" iconType="circle" wrapperStyle={{ fontSize: chartFontSize }}
              formatter={(value) => <span style={{ color: 'var(--mantine-color-text)' }}>{String(value)}</span>} />
            <Tooltip formatter={(v) => format(Number(v))} {...tooltipStyle} />
          </PieChart>
        ) : widget.chart === 'line' ? (
          <LineChart data={points}>
            <CartesianGrid stroke="var(--mantine-color-default-border)" strokeDasharray="3 3" />
            <XAxis dataKey="label" tick={tick} />
            <YAxis tick={tick} width={48} tickFormatter={compact} />
            <Tooltip formatter={(v) => format(Number(v))} {...tooltipStyle} />
            <Line dataKey="value" name={widget.caption} stroke={palette[0]} strokeWidth={2} isAnimationActive={false} />
          </LineChart>
        ) : (
          <BarChart data={points}>
            <CartesianGrid stroke="var(--mantine-color-default-border)" strokeDasharray="3 3" vertical={false} />
            <XAxis dataKey="label" tick={tick} />
            <YAxis tick={tick} width={48} tickFormatter={compact} />
            <Tooltip formatter={(v) => format(Number(v))} cursor={{ fill: 'var(--mantine-color-default-hover)' }} {...tooltipStyle} />
            <Bar dataKey="value" name={widget.caption} isAnimationActive={false}>
              {points.map((p, i) => <Cell key={p.key} fill={palette[i % palette.length]} />)}
            </Bar>
          </BarChart>
        )}
      </ResponsiveContainer>
    </div>
  )
}

/** The top rows of a list view (its columns, the widget sort), each linking to its detail view. */
export function ListWidget({ entity, widget, zoneMode }: { entity: EntityMeta; widget: ListWidgetMeta; zoneMode?: ZoneMode }) {
  const view = findListView(entity, widget.view)
  // Latest-value columns of time series are not row data (no select field): list widgets show member columns only.
  const columns = listColumns(entity, view).filter((c) => !c.series && !(view.hiddenColumns ?? []).includes(c.member.name)).slice(0, 5)
  const rows = useInfiniteRows(entity, withZoneMode(listRequest(entity, widget, columns.map((c) => c.field), view.sort), zoneMode))
  if (rows.isPending) return <Busy />
  if (rows.isError) return <ProblemAlert error={rows.error} title={t('dashboard.loadFailed')} onRetry={() => void rows.refetch()} />
  const items: Row[] = (rows.data.pages[0]?.rows ?? []).slice(0, widget.take)
  const key = countField(entity)
  return (
    <Stack gap={4}>
      {items.length === 0 ? (
        <Text c="dimmed" fz="sm" ta="center" p="md">{t('dashboard.noData')}</Text>
      ) : (
        <Table.ScrollContainer minWidth={320}>
          <Table fz="sm" verticalSpacing={4} highlightOnHover data-testid="keel-dashboard-list">
            <Table.Thead>
              <Table.Tr>{columns.map((c) => <Table.Th key={c.id}>{c.caption}</Table.Th>)}</Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {items.map((row, i) => {
                const id = key ? row[key] : undefined
                return (
                  <Table.Tr key={typeof id === 'string' ? id : i} data-testid="keel-dashboard-list-row">
                    {columns.map((c, j) => (
                      <Table.Td key={c.id}>
                        {j === 0 && typeof id === 'string' ? (
                          <Anchor component={Link} to={paths.detail(entity.id, id)} fz="sm">
                            <CellValue value={row[c.field]} column={c} row={row} entity={entity} />
                          </Anchor>
                        ) : (
                          <CellValue value={row[c.field]} column={c} row={row} entity={entity} />
                        )}
                      </Table.Td>
                    ))}
                  </Table.Tr>
                )
              })}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      )}
      <Anchor component={Link} to={paths.list(entity.id)} search={widget.view ? ({ view: widget.view } as never) : undefined} fz="xs">
        {t('dashboard.openList')}
      </Anchor>
    </Stack>
  )
}

/** A telemetry trend (the trend view with one chart and the widget's range preset). */
export function TrendWidget({ entity, widget, zoneMode }: { entity: EntityMeta; widget: TrendWidgetMeta; zoneMode?: ZoneMode }) {
  const chart = (entity.trendCharts ?? []).find((c) => c.name === widget.chart)
  if (!chart) return <Text c="dimmed" fz="sm">{t('dashboard.noData')}</Text>
  return <TrendView entity={entity} charts={[chart]} range={widget.range} height={220} zoneMode={zoneMode} bucket={widget.bucket} />
}

export function TextWidget({ widget }: { widget: TextWidgetMeta }) {
  return <SafeMarkdown source={widget.markdown} />
}
