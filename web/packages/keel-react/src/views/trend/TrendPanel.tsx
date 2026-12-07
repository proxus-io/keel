import { Stack, Text } from '@mantine/core'
import { useMeta } from '../../api/hooks'
import type { EntityMeta, MetaDocument } from '../../api/types'
import type { TrendChartMeta } from '../../api/trendTypes'
import { t } from '../../i18n/i18n'
import type { PanelProps } from '../../registry/registry'
import { TrendView } from './TrendView'

/** Telemetry entities with charts scoped to `entityId` (`[TrendChart(Scope = .., ScopeEntity = ..)]`), as trimmed for the caller. */
export const scopedCharts = (meta: MetaDocument | undefined, entityId: string): { entity: EntityMeta; charts: TrendChartMeta[] }[] =>
  (meta?.entities ?? [])
    .filter((e) => e.kind === 'telemetry')
    .map((e) => ({ entity: e, charts: (e.trendCharts ?? []).filter((c) => c.scopeEntity === entityId && c.scope !== null) }))
    .filter((x) => x.charts.length > 0)

/**
 * The Trends tab of an entity's detail view (layout panel `panel:trends`): every trend chart scoped to the entity, filtered to the
 * object (`scope = id`). The server adds the panel only when the caller can read such a chart; the readings stay under telemetry security.
 */
export function TrendPanel({ entity, id }: PanelProps) {
  const meta = useMeta()
  const scoped = scopedCharts(meta.data, entity.id)
  if (scoped.length === 0) return <Text c="dimmed" fz="sm" data-testid="keel-trend-empty">{t('trend.panelEmpty')}</Text>
  return (
    <Stack gap="sm" data-testid="keel-trend-panel">
      {scoped.flatMap(({ entity: telemetry, charts }) =>
        charts.map((chart) => (
          <TrendView key={`${telemetry.id}:${chart.name}`} entity={telemetry} charts={[chart]} title height={260}
            filter={{ field: chart.scope ?? '', op: 'eq', value: id }} />
        )),
      )}
    </Stack>
  )
}
