import { Menu } from '@mantine/core'
import { IconBellPlus, IconCalendarTime } from '@tabler/icons-react'
import { useCanSchedule } from '../api/schedulesApi'
import { t } from '../i18n/i18n'
import { openScheduleDialog } from './scheduleBus'
import type { ScheduleDraft } from './scheduleModel'

/**
 * "Schedule…" (reports) or "Notify me…" (subscriptions) in any menu: opens the schedule dialog with the draft of the place it sits in.
 * Rendered only when schedules are on and the caller may create them (not under view-as). `divider` adds a divider above it.
 */
export function ScheduleMenuItem({ draft, kind = 'report', divider, testId }: {
  /** The draft at click time (null: nothing to schedule, the item is disabled). */
  draft: () => ScheduleDraft | null
  kind?: 'report' | 'subscription'
  divider?: boolean
  testId?: string
}) {
  if (!useCanSchedule()) return null
  const report = kind === 'report'
  return (
    <>
      {divider ? <Menu.Divider /> : null}
      <Menu.Item
        leftSection={report ? <IconCalendarTime size={14} /> : <IconBellPlus size={14} />}
        onClick={() => {
          const d = draft()
          if (d) openScheduleDialog(d)
        }}
        data-testid={testId ?? (report ? 'keel-schedule-item' : 'keel-notify-item')}
      >
        {t(report ? 'schedules.scheduleItem' : 'schedules.notifyItem')}
      </Menu.Item>
    </>
  )
}
