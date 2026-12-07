import { Anchor, Button, Group, Paper, Stack, Text, Title } from '@mantine/core'
import { IconCalendarTime } from '@tabler/icons-react'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { useCalendars } from '../api/calendarsApi'
import type { EntityMeta, Row } from '../api/types'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { CalendarEditorDialog } from './CalendarEditorDialog'
import { CalendarBadge, shiftsText } from './CalendarsPage'

/**
 * The work calendar assigned to an object (its readable `[WorkCalendar]` member): production-day start, shifts and holidays at a
 * glance, and the calendar editor (read-only unless the caller manages calendars). Nothing for entities without such a member.
 */
export function WorkCalendarPanel({ entity, object }: { entity: EntityMeta; object: Row }) {
  const member = entity.members.find((m) => m.workCalendar && m.canRead)
  const calendars = useCalendars(!!member)
  const { readOnly: appReadOnly } = useKeel()
  const [open, setOpen] = useState(false)
  if (!member) return null
  const raw = object[member.name]
  const name = typeof raw === 'string' && raw ? raw : null
  const calendar = name ? (calendars.data?.items ?? []).find((c) => c.name === name) ?? null : null
  const canManage = !!calendars.data?.canManage && !appReadOnly
  return (
    <Paper withBorder radius="sm" p="sm" data-testid="keel-work-calendar" data-calendar={name ?? ''}>
      <Stack gap={6}>
        <Group justify="space-between" wrap="wrap" gap="xs">
          <Group gap={6}>
            <IconCalendarTime size={16} aria-hidden />
            <Title order={2} fz="sm">{t('calendars.panelTitle', { member: member.caption })}</Title>
            {name ? <CalendarBadge name={calendar?.caption || name} /> : null}
          </Group>
          <Group gap="xs">
            {calendar ? (
              <Button size="compact-xs" variant="light" onClick={() => setOpen(true)} data-testid="keel-work-calendar-edit">
                {canManage ? t('calendars.editCalendar') : t('calendars.view')}
              </Button>
            ) : null}
            <Anchor component={Link} to={paths.calendars()} fz="xs">{t('calendars.manage')}</Anchor>
          </Group>
        </Group>
        {!name ? (
          <Text fz="sm" c="dimmed">{t('calendars.panelNone')}</Text>
        ) : calendars.isLoading ? null : !calendar ? (
          <Text fz="sm" c="dimmed">{t('calendars.panelUnknown', { name })}</Text>
        ) : (
          <Stack gap={2}>
            <Text fz="sm">{t('calendars.panelDayStart', { time: calendar.definition.productionDayStart ?? '00:00' })}</Text>
            <Text fz="sm" data-testid="keel-work-calendar-shifts">{shiftsText(calendar) || t('calendars.noShifts')}</Text>
            <Text fz="xs" c="dimmed">{t('calendars.panelHolidays', { count: calendar.definition.holidays?.length ?? 0 })}</Text>
          </Stack>
        )}
      </Stack>
      <CalendarEditorDialog calendar={calendar} opened={open && calendar !== null} readOnly={!canManage} onClose={() => setOpen(false)} />
    </Paper>
  )
}
