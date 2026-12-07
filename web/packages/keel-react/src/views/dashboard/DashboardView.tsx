import { ActionIcon, Card, Grid, Group, Loader, Stack, Text, Title, Tooltip } from '@mantine/core'
import { IconRefresh } from '@tabler/icons-react'
import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import type { DashboardMeta, DashboardWidgetMeta } from '../../api/dashboardTypes'
import { KeelApiError } from '../../api/client'
import { keelKeys, useMeta } from '../../api/hooks'
import type { EntityMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import { findEntity } from '../../model'
import { ProblemAlert, ViewProblem } from '../common/ProblemAlert'
import { dashboardEntities } from './dashboardModel'
import { ChartWidget, KpiWidget, ListWidget, TextWidget, TrendWidget } from './DashboardWidgets'
import type { ZoneMode } from '../../api/calendarTypes'
import { dashboardHasBusinessZone, hasBusinessZone, useZoneMode } from '../trend/zoneMode'
import { ZoneModeSwitch } from '../trend/ZoneModeSwitch'
import { ScheduleButton } from '../../schedules/ScheduleButton'
import { dashboardDraft } from '../../schedules/scheduleModel'

function WidgetBody({ widget, entity, now, mode }: { widget: DashboardWidgetMeta; entity: EntityMeta | undefined; now: number; mode: ZoneMode | null }) {
  if (widget.kind === 'text') return <TextWidget widget={widget} />
  if (!entity) return <Text c="dimmed" fz="sm">{t('dashboard.noData')}</Text>
  // The dashboard's zone mode reaches widgets over entities with a business zone only (others keep the viewer zone).
  const zoneMode = mode !== null && hasBusinessZone(entity) ? mode : undefined
  switch (widget.kind) {
    case 'kpi':
      return <KpiWidget entity={entity} widget={widget} now={now} zoneMode={zoneMode} />
    case 'chart':
      return <ChartWidget entity={entity} widget={widget} zoneMode={zoneMode} />
    case 'list':
      return <ListWidget entity={entity} widget={widget} zoneMode={zoneMode} />
    case 'trend':
      return <TrendWidget entity={entity} widget={widget} zoneMode={zoneMode} />
  }
}

/**
 * A dashboard (`meta.dashboards`, declared in C# with `DashboardBuilder`): widget tiles as cards on a 12-column responsive grid (full
 * width on phones, half on tablets, the declared span on wide screens). The server sends only widgets the caller may see, each querying
 * through the regular, permission-checked APIs. Live changes of the underlying entities refresh the tiles (SSE invalidation of their
 * queries); `refreshSeconds` reloads everything on an interval too, and the refresh button on demand.
 */
export function DashboardView({ dashboard }: { dashboard: DashboardMeta }) {
  const meta = useMeta()
  const queryClient = useQueryClient()
  const [now, setNow] = useState(() => Date.now())
  const entities = dashboardEntities(dashboard)
  const entityKey = entities.join('|')
  // "Plant time / My time / UTC" when a widget reads an entity with a business zone (remembered per dashboard).
  const business = dashboardHasBusinessZone(dashboard, meta.data)
  const [zoneMode, setZoneMode] = useZoneMode(`dashboard:${dashboard.id}`)

  const refresh = () => {
    setNow(Date.now())
    for (const e of entityKey.split('|')) if (e) void queryClient.invalidateQueries({ queryKey: keelKeys.entity(e) })
  }

  useEffect(() => {
    if (dashboard.refreshSeconds <= 0) return
    const timer = window.setInterval(() => {
      if (document.visibilityState !== 'visible') return
      setNow(Date.now())
      for (const e of entityKey.split('|')) if (e) void queryClient.invalidateQueries({ queryKey: keelKeys.entity(e) })
    }, dashboard.refreshSeconds * 1000)
    return () => window.clearInterval(timer)
  }, [dashboard.refreshSeconds, entityKey, queryClient])

  return (
    <Stack gap="sm" data-testid="keel-dashboard" data-dashboard={dashboard.id}>
      <Group justify="space-between" wrap="nowrap">
        <Title order={2} fz="h3">{dashboard.caption}</Title>
        <Group gap="xs" wrap="nowrap">
          {business ? <ZoneModeSwitch value={zoneMode} onChange={setZoneMode} /> : null}
          {dashboard.refreshSeconds > 0 ? (
            <Text fz="xs" c="dimmed" visibleFrom="sm">{t('dashboard.refreshEvery', { seconds: dashboard.refreshSeconds })}</Text>
          ) : null}
          <ScheduleButton draft={() => dashboardDraft(dashboard)} testId="keel-dashboard-schedule" />
          <Tooltip label={t('dashboard.refresh')}>
            <ActionIcon variant="default" aria-label={t('dashboard.refresh')} onClick={refresh} data-testid="keel-dashboard-refresh">
              <IconRefresh size={16} />
            </ActionIcon>
          </Tooltip>
        </Group>
      </Group>
      {dashboard.widgets.length === 0 ? <Text c="dimmed">{t('dashboard.empty')}</Text> : null}
      <Grid gap="sm">
        {dashboard.widgets.map((widget) => (
          <Grid.Col key={widget.id} span={{ base: 12, sm: widget.span <= 6 ? 6 : 12, lg: widget.span }}>
            <Card withBorder radius="md" padding="sm" h="100%" className="keel-dashboard-tile"
              data-testid="keel-dashboard-widget" data-widget={widget.id} data-kind={widget.kind}>
              <Card.Section inheritPadding py={6} withBorder>
                <Text fw={600} fz="sm" component="h3" m={0}>{widget.caption}</Text>
              </Card.Section>
              <Card.Section inheritPadding py="sm">
                {meta.isPending ? <Loader size="xs" /> : <WidgetBody widget={widget} now={now} mode={business ? zoneMode : null}
                  entity={widget.kind === 'text' ? undefined : findEntity(meta.data, widget.entity)} />}
              </Card.Section>
            </Card>
          </Grid.Col>
        ))}
      </Grid>
    </Stack>
  )
}

/** The dashboard of the `/_keel/dashboards/$dashboardId` route (the same 404 for unknown and hidden dashboards). */
export function DashboardPage({ dashboardId }: { dashboardId: string }) {
  const meta = useMeta()
  if (meta.isPending) {
    return (
      <Group justify="center" mt="xl">
        <Loader size="sm" aria-label={t('common.loading')} />
      </Group>
    )
  }
  if (meta.isError) return <ProblemAlert error={meta.error} />
  const dashboard = (meta.data.dashboards ?? []).find((d) => d.id === dashboardId)
  if (!dashboard) return <ViewProblem error={new KeelApiError(404, { detail: t('dashboard.unknown') }, 'Not found')} />
  return <DashboardView key={dashboard.id} dashboard={dashboard} />
}
