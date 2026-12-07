import { Paper, Table, Text } from '@mantine/core'
import { useGroups } from '../../api/hooks'
import { aggregateKey, type AggregateSpec, type Criteria, type EntityMeta } from '../../api/types'
import { formatNumber, formatValue } from '../../format'
import type { TimeRange } from '../list/filterModel'
import { seriesMember, valueMember } from './TelemetryChart'
import { t } from '../../i18n/i18n'
import { chartFontSize, chartTableFontSize } from './chartColors'

/** Grouped statistics over the whole filtered range (server-side GROUP BY in ClickHouse): count, avg, min, max. */
export function TelemetryStats({ entity, filter, range }: { entity: EntityMeta; filter: Criteria | null; range: TimeRange }) {
  const dimension = seriesMember(entity)
  const measure = valueMember(entity)
  const aggregates: AggregateSpec[] = measure
    ? (['avg', 'min', 'max'] as const).map((fn) => ({ field: measure.name, fn }))
    : []
  const stats = useGroups(entity, {
    ...(filter ? { filter } : {}),
    groupBy: dimension?.name ?? null,
    aggregates,
    ...(dimension ? { sort: [{ field: dimension.name }] } : {}),
    from: range.from,
    to: range.to,
  })
  const fmt = (v: number | null | undefined) => (v === null || v === undefined ? '–' : formatValue(v, 'double'))
  return (
    <Paper withBorder p="xs" radius="sm" data-testid="keel-telemetry-stats">
      <Text fz={chartFontSize} fw={600} mb={4}>
        {dimension ? t('telemetry.statsBy', { member: dimension.caption }) : t('telemetry.stats')}
      </Text>
      <Table fz={chartTableFontSize} verticalSpacing={2} withRowBorders={false}>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>{dimension?.caption ?? t('common.all')}</Table.Th>
            <Table.Th ta="right">{t('telemetry.count')}</Table.Th>
            {measure ? (
              <>
                <Table.Th ta="right">{t('telemetry.avg')}</Table.Th>
                <Table.Th ta="right">{t('telemetry.min')}</Table.Th>
                <Table.Th ta="right">{t('telemetry.max')}</Table.Th>
              </>
            ) : null}
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {(stats.data?.groups ?? []).map((g, i) => (
            <Table.Tr key={i}>
              <Table.Td>{g.key === undefined ? t('common.all') : g.key === null ? t('common.empty') : String(g.key)}</Table.Td>
              <Table.Td ta="right">{formatNumber(g.count, 'int64')}</Table.Td>
              {aggregates.map((a) => (
                <Table.Td ta="right" key={aggregateKey(a)}>
                  {fmt(g.aggregates[aggregateKey(a)])}
                </Table.Td>
              ))}
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Paper>
  )
}
