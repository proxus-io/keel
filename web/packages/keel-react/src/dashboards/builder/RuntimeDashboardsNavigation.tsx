import { NavLink, Text } from '@mantine/core'
import { IconLayoutDashboard, IconLayoutGrid, IconPlus, IconStarFilled } from '@tabler/icons-react'
import { Link, useLocation } from '@tanstack/react-router'
import { useKeel } from '../../context'
import { t } from '../../i18n/i18n'
import { useDashboards } from '../api/hooks'
import { dashPaths } from './dashPaths'
import { navigationOrder } from './model/listModel'
import { useDashboardPrefs } from './model/prefs'

const MAX_ITEMS = 8

/**
 * Navigation group of runtime dashboards: starred, then recently opened, then the rest (at most {@link MAX_ITEMS}); "All dashboards"
 * (list page) and "New dashboard" when the caller may create. Nothing when the server serves no runtime dashboards.
 */
export function RuntimeDashboardsNavigation({ onNavigate }: { onNavigate?: () => void }) {
  const list = useDashboards()
  const prefs = useDashboardPrefs()
  const location = useLocation()
  const { readOnly } = useKeel()
  if (!list.isSuccess) return null
  const items = navigationOrder(list.data.items, prefs.starred, prefs.recent, MAX_ITEMS)
  const canCreate = list.data.canCreate && !readOnly
  if (items.length === 0 && !canCreate && list.data.items.length === 0) return null
  const path = location.pathname
  return (
    <div data-testid="keel-nav-runtime-dashboards">
      <Text fz="xs" className="keel-nav-group" px="sm" mb={4}>{t('dashbuild.nav')}</Text>
      {items.map((d) => {
        const to = dashPaths.view(d.id)
        const active = path.endsWith(to) || path.endsWith(`${to}/edit`)
        return (
          <NavLink key={d.id} component={Link} to={to} label={d.title} active={active} onClick={onNavigate} aria-current={active ? 'page' : undefined}
            leftSection={prefs.starred.includes(d.id) ? <IconStarFilled size={14} color="var(--mantine-color-yellow-6)" /> : <IconLayoutDashboard size={16} />}
            data-testid="keel-nav-runtime-dashboard" />
        )
      })}
      <NavLink component={Link} to={dashPaths.list()} label={t('dashbuild.nav.all')} leftSection={<IconLayoutGrid size={16} />}
        active={path.endsWith(dashPaths.list())} onClick={onNavigate} data-testid="keel-nav-dashboards-all" />
      {canCreate ? (
        <NavLink component={Link} to={dashPaths.create()} label={t('dashbuild.list.new')} leftSection={<IconPlus size={16} />}
          active={path.endsWith('/_keel/d/new')} onClick={onNavigate} data-testid="keel-nav-dashboards-new" />
      ) : null}
    </div>
  )
}
