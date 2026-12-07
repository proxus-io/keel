import { Menu } from '@mantine/core'
import { IconBellPlus, IconCalendarTime } from '@tabler/icons-react'
import { useCanSchedule } from '../api/schedulesApi'
import type { EntityMeta } from '../api/types'
import { t } from '../i18n/i18n'
import type { SetChoice } from '../objectSets/objectSetModel'
import { openScheduleDialog } from './scheduleBus'
import { objectSetExportDraft, objectSetSubscriptionDraft } from './scheduleModel'

/** The object-set menu's "Schedule export…" and "Notify me…" submenus (one entry per set of the list's entity). */
export function ObjectSetScheduleItems({ entity, choices, select }: { entity: EntityMeta; choices: readonly SetChoice[]; select?: () => string[] }) {
  if (!useCanSchedule() || choices.length === 0) return null
  const exportable = entity.kind === 'entity' && entity.operations.export === true
  return (
    <>
      <Menu.Divider />
      {exportable ? (
        <Menu.Sub>
          <Menu.Sub.Target>
            <Menu.Sub.Item leftSection={<IconCalendarTime size={14} />} data-testid="keel-object-set-schedule">{t('schedules.scheduleSet')}</Menu.Sub.Item>
          </Menu.Sub.Target>
          <Menu.Sub.Dropdown>
            {choices.map((c) => (
              <Menu.Item key={c.name} onClick={() => openScheduleDialog(objectSetExportDraft(entity, c, select?.()))} data-set={c.name}>
                {c.caption}
              </Menu.Item>
            ))}
          </Menu.Sub.Dropdown>
        </Menu.Sub>
      ) : null}
      <Menu.Sub>
        <Menu.Sub.Target>
          <Menu.Sub.Item leftSection={<IconBellPlus size={14} />} data-testid="keel-object-set-notify">{t('schedules.notifySet')}</Menu.Sub.Item>
        </Menu.Sub.Target>
        <Menu.Sub.Dropdown>
          {choices.map((c) => (
            <Menu.Item key={c.name} onClick={() => openScheduleDialog(objectSetSubscriptionDraft(c))} data-set={c.name}>
              {c.caption}
            </Menu.Item>
          ))}
        </Menu.Sub.Dropdown>
      </Menu.Sub>
    </>
  )
}
