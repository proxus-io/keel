import { NavLink } from '@mantine/core'
import { IconCalendarTime } from '@tabler/icons-react'
import { Link, useLocation } from '@tanstack/react-router'
import { useScheduleInfo } from '../api/schedulesApi'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'

/** Navigation entry "My schedules" (only when schedules are on). */
export function SchedulesNavigation({ onNavigate }: { onNavigate?: () => void }) {
  const info = useScheduleInfo()
  const location = useLocation()
  if (!info.isSuccess) return null
  return (
    <div>
      <NavLink component={Link} to={paths.schedules()} label={t('schedules.nav')} active={location.pathname.endsWith('/_keel/schedules')}
        leftSection={<IconCalendarTime size={16} />} onClick={onNavigate} data-testid="keel-nav-schedules" />
    </div>
  )
}
