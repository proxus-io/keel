import { Group, Loader, NavLink, Text } from '@mantine/core'
import { IconLayoutDashboard } from '@tabler/icons-react'
import { Link, useLocation } from '@tanstack/react-router'
import { useEffect, type ReactNode } from 'react'
import type { DashboardMeta } from '../../api/dashboardTypes'
import { useMeta } from '../../api/hooks'
import { t } from '../../i18n/i18n'
import { useUiSettings } from '../../settings/SettingsProvider'
import { paths } from '../../shell/paths'
import { DashboardView } from './DashboardView'
import { dashboardOfChoice, rememberDashboardCaptions } from './dashboardModel'

/** The caller's dashboards in navigation order (group, then `order`, then caption). */
export const orderedDashboards = (dashboards: readonly DashboardMeta[]): DashboardMeta[] =>
  [...dashboards].sort((a, b) => a.order - b.order || a.caption.localeCompare(b.caption))

/** Navigation entries of the dashboards the caller may see, grouped by their navigation group (nothing when there are none). */
export function DashboardNavigation({ onNavigate }: { onNavigate?: () => void }) {
  const meta = useMeta()
  const location = useLocation()
  const dashboards = orderedDashboards(meta.data?.dashboards ?? [])
  useEffect(() => rememberDashboardCaptions(dashboards), [dashboards])
  if (dashboards.length === 0) return null
  const groups = new Map<string, { caption: string; items: DashboardMeta[] }>()
  for (const d of dashboards) {
    const key = d.navigationGroup ?? ''
    const group = groups.get(key) ?? { caption: d.navigationCaption ?? t('dashboard.nav'), items: [] }
    group.items.push(d)
    groups.set(key, group)
  }
  return (
    <>
      {[...groups.entries()].map(([key, group]) => (
        <div key={key} data-testid="keel-nav-dashboards">
          <Text fz="xs" className="keel-nav-group" px="sm" mb={4}>{group.caption}</Text>
          {group.items.map((d) => {
            const to = paths.dashboard(d.id)
            const active = location.pathname.endsWith(to)
            return (
              <NavLink key={d.id} component={Link} to={to} label={d.caption} active={active} onClick={onNavigate}
                leftSection={<IconLayoutDashboard size={16} />} aria-current={active ? 'page' : undefined} data-testid="keel-nav-dashboard" />
            )
          })}
        </div>
      ))}
    </>
  )
}

/**
 * The app's start page: the dashboard chosen in the `ui.startPage` setting (when it exists and the caller may see it), else `fallback`
 * (the app's own home).
 */
export function KeelStartPage({ fallback }: { fallback: ReactNode }) {
  const ui = useUiSettings()
  const meta = useMeta()
  if (ui.startPage === 'home') return <>{fallback}</>
  if (meta.isPending) {
    return (
      <Group justify="center" mt="xl">
        <Loader size="sm" aria-label={t('common.loading')} />
      </Group>
    )
  }
  const dashboards = meta.data?.dashboards ?? []
  const id = dashboardOfChoice(dashboards, ui.startPage)
  const dashboard = id ? dashboards.find((d) => d.id === id) : undefined
  return dashboard ? <DashboardView key={dashboard.id} dashboard={dashboard} /> : <>{fallback}</>
}
