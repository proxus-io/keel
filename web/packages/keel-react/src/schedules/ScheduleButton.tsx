import { ActionIcon, Tooltip } from '@mantine/core'
import { IconBellPlus, IconCalendarTime } from '@tabler/icons-react'
import { useCanSchedule } from '../api/schedulesApi'
import { t } from '../i18n/i18n'
import { openScheduleDialog } from './scheduleBus'
import type { ScheduleDraft } from './scheduleModel'

/** A header icon button "Schedule…" (dashboards) or "Notify me…" / "Watch" (detail views); hidden unless the caller may schedule. */
export function ScheduleButton({ draft, kind = 'report', label, testId }: {
  draft: () => ScheduleDraft
  kind?: 'report' | 'subscription'
  label?: string
  testId?: string
}) {
  if (!useCanSchedule()) return null
  const text = label ?? t(kind === 'report' ? 'schedules.scheduleItem' : 'schedules.notifyItem')
  return (
    <Tooltip label={text}>
      <ActionIcon variant="default" aria-label={text} onClick={() => openScheduleDialog(draft())}
        data-testid={testId ?? (kind === 'report' ? 'keel-schedule-button' : 'keel-notify-button')}>
        {kind === 'report' ? <IconCalendarTime size={16} /> : <IconBellPlus size={16} />}
      </ActionIcon>
    </Tooltip>
  )
}
