import { ActionIcon, NavLink, Tooltip } from '@mantine/core'
import { IconBuilding, IconUserCircle, IconUsers } from '@tabler/icons-react'
import { Link, useLocation } from '@tanstack/react-router'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { useMe } from './hooks'

/**
 * Navigation entries of user administration: "Users" for role sets with `Keel.$users` (meta `users.canAdmin`) and "Tenants" for
 * operators (`/api/me` `operator`). Nothing is shown when the server has no user directory (`/api/me` 404).
 */
export function UsersNavigation({ canAdmin, onNavigate }: { canAdmin: boolean; onNavigate?: () => void }) {
  const location = useLocation()
  const me = useMe()
  const operator = me.data?.operator === true
  if (!canAdmin && !operator) return null
  return (
    <div>
      {canAdmin ? (
        <NavLink component={Link} to={paths.users()} label={t('users.nav')} active={location.pathname.includes('/_keel/users')}
          leftSection={<IconUsers size={16} />} onClick={onNavigate} data-testid="keel-nav-users" />
      ) : null}
      {operator ? (
        <NavLink component={Link} to={paths.tenants()} label={t('tenants.nav')} active={location.pathname.endsWith('/_keel/tenants')}
          leftSection={<IconBuilding size={16} />} onClick={onNavigate} data-testid="keel-nav-tenants" />
      ) : null}
    </div>
  )
}

/** Header button to "My account" (`/_keel/account`); hidden while `/api/me` is unavailable. */
export function AccountButton() {
  const me = useMe()
  if (!me.data) return null
  const label = t('account.nav')
  return (
    <Tooltip label={label}>
      <ActionIcon component={Link} to={paths.account()} variant="default" size="md" aria-label={label} data-testid="keel-account-button">
        <IconUserCircle size={16} />
      </ActionIcon>
    </Tooltip>
  )
}
