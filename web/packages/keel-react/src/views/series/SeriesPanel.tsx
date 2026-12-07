import { Alert, Badge, Group, Paper, SimpleGrid, Stack, Text, UnstyledButton } from '@mantine/core'
import { useState } from 'react'
import type { SeriesMeta } from '../../api/seriesTypes'
import { formatDateTime } from '../../format'
import { t } from '../../i18n/i18n'
import type { PanelProps } from '../../registry/registry'
import { ProblemAlert } from '../common/ProblemAlert'
import { TrendView } from '../trend/TrendView'
import { useLatestSeries, useObjectSeriesSource, useSeriesOverview } from './seriesHooks'
import { formatSeriesValue, lastBucket, seriesChart, seriesEntity, seriesValues } from './seriesModel'
import { Sparkline } from './Sparkline'

const OVERVIEW_RANGE = '24h'

/**
 * The Series tab of a detail view (layout panel `panel:series`): one card per time-series property the caller may read — caption,
 * latest value with its unit and time, and a 24 h sparkline — and the full trend chart of the selected series (range presets, zoom,
 * live, CSV). Readings are read through the object's series endpoints, so object, series and telemetry permissions all apply.
 */
export function SeriesPanel({ entity, id }: PanelProps) {
  const series = entity.series ?? []
  const [selected, setSelected] = useState<string | null>(null)
  const overview = useSeriesOverview(entity, id, series, OVERVIEW_RANGE)
  const latest = useLatestSeries(entity, [id])
  const source = useObjectSeriesSource(entity.id, id)
  const current = series.find((s) => s.name === selected) ?? series[0] ?? null
  if (!current) return <Text c="dimmed" fz="sm" data-testid="keel-series-empty">{t('series.panelEmpty')}</Text>
  const latestOf = (s: SeriesMeta): { value: number | null; time: string | null } => {
    if (s.rollup) {
      const last = lastBucket(overview.data, s)
      return last ? { value: last.value, time: new Date(last.time).toISOString() } : { value: null, time: null }
    }
    const v = latest.data?.items.find((i) => i.id === id)?.values[s.name]
    return v ? { value: v.value, time: v.time } : { value: null, time: null }
  }
  const rollups = overview.data?.rollups ?? []
  return (
    <Stack gap="sm" data-testid="keel-series-panel" aria-label={t('series.label', { entity: entity.caption })}>
      {overview.isError ? <ProblemAlert error={overview.error} onRetry={() => void overview.refetch()} /> : null}
      {rollups.some((r) => r.truncated) ? (
        <Alert variant="light" p={6} fz="xs" data-demo-info="" data-testid="keel-series-truncated">{t('series.rollupTruncated')}</Alert>
      ) : null}
      <SimpleGrid cols={{ base: 1, sm: 2, lg: 3 }} spacing="xs">
        {series.map((s) => {
          const value = latestOf(s)
          const active = s.name === current.name
          const rollup = s.rollup ? rollups.find((r) => r.relation === s.rollup?.relation) : undefined
          return (
            <UnstyledButton key={s.name} onClick={() => setSelected(s.name)} aria-pressed={active} aria-label={t('series.show', { series: s.caption })}
              data-testid="keel-series-card" data-series={s.name}>
              <Paper withBorder p="xs" radius="sm" style={active ? { borderColor: 'var(--mantine-primary-color-filled)' } : undefined}>
                <Group justify="space-between" wrap="nowrap" gap="xs">
                  <Stack gap={0} miw={0}>
                    <Text fz="xs" c="dimmed" truncate>{s.caption}</Text>
                    <Text fw={600} fz="lg" data-testid="keel-series-latest">
                      {value.value === null ? t('series.noData') : formatSeriesValue(value.value, s.unit)}
                    </Text>
                    {value.time ? <Text fz="xs" c="dimmed">{t('series.at', { time: formatDateTime(value.time) })}</Text> : null}
                  </Stack>
                  <Sparkline values={seriesValues(overview.data, s)} step={s.interpolation === 'step'}
                    label={t('series.sparkline', { series: s.caption, range: t(`trend.preset.${OVERVIEW_RANGE}`) })} />
                </Group>
                {s.rollup ? (
                  <Group gap={4} mt={4}>
                    <Badge size="xs" variant="light" styles={{ root: { textTransform: 'none' } }}>{t('series.rollup', { relation: s.rollup.relation })}</Badge>
                    {rollup ? <Text fz="xs" c="dimmed">{t('series.rollupObjects', { count: rollup.objects })}</Text> : null}
                  </Group>
                ) : null}
              </Paper>
            </UnstyledButton>
          )
        })}
      </SimpleGrid>
      <TrendView key={current.name} entity={seriesEntity(entity, series)} charts={[seriesChart(current)]} title height={260} source={source} />
    </Stack>
  )
}
