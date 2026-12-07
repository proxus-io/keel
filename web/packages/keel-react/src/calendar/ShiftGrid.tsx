import { ActionIcon, Badge, Button, Checkbox, Group, Stack, Table, Text, TextInput, Tooltip } from '@mantine/core'
import { TimeInput } from '@mantine/dates'
import { IconPlus, IconTrash } from '@tabler/icons-react'
import type { Weekday } from '../api/calendarTypes'
import { currentWeekStart } from '../api/periods'
import { currentFormatLocale, t } from '../i18n/i18n'
import { crossesMidnight, MAX_SHIFTS, newShift, toggleDay, weekdayLabels, weekOrder, type ShiftForm } from './calendarModel'

interface DayChecksProps {
  days: readonly Weekday[]
  onChange: (days: Weekday[]) => void
  /** Accessible name of each box: "{day} · {row}". */
  row: string
  disabled?: boolean
  error?: boolean
  testId: string
}

/** One checkbox per weekday, in the formatting locale's week order and names. */
export function DayChecks({ days, onChange, row, disabled, error, testId }: DayChecksProps) {
  const labels = weekdayLabels(currentFormatLocale())
  return (
    <Group gap={6} wrap="nowrap" data-testid={testId} data-error={error || undefined}>
      {weekOrder(currentWeekStart()).map((d) => (
        <Checkbox key={d} size="xs" label={labels[d]} checked={days.includes(d)} disabled={disabled} error={error}
          aria-label={t('calendars.dayOf', { day: labels[d], row })} data-day={d}
          onChange={(e) => onChange(toggleDay(days, d, e.currentTarget.checked))} />
      ))}
    </Group>
  )
}

export interface ShiftGridProps {
  shifts: ShiftForm[]
  onChange: (shifts: ShiftForm[]) => void
  errors: Record<string, string>
  readOnly: boolean
}

/**
 * The shift pattern: one row per shift (name, caption, start, end, the weekdays it starts on). A shift whose end is not after its start
 * crosses midnight and is marked "+1 day".
 */
export function ShiftGrid({ shifts, onChange, errors, readOnly }: ShiftGridProps) {
  const set = (i: number, patch: Partial<ShiftForm>) => onChange(shifts.map((s, j) => (j === i ? { ...s, ...patch } : s)))
  const err = (key: string) => (errors[key] ? t(errors[key]) : undefined)
  return (
    <Stack gap={6}>
      <Table.ScrollContainer minWidth={760}>
        <Table verticalSpacing={4} data-testid="keel-calendar-shifts">
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('calendars.shift.name')}</Table.Th>
              <Table.Th>{t('calendars.shift.caption')}</Table.Th>
              <Table.Th>{t('calendars.shift.start')}</Table.Th>
              <Table.Th>{t('calendars.shift.end')}</Table.Th>
              <Table.Th>{t('calendars.shift.days')}</Table.Th>
              <Table.Th aria-label={t('calendars.shift.remove')} />
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {shifts.map((s, i) => {
              const row = s.name || String(i + 1)
              return (
                <Table.Tr key={s.key} data-testid="keel-calendar-shift" data-shift={s.name}>
                  <Table.Td>
                    <TextInput size="xs" w={110} value={s.name} readOnly={readOnly} maxLength={64} error={err(`shifts.${i}.name`)}
                      aria-label={t('calendars.shiftField', { field: t('calendars.shift.name'), row })} data-testid="keel-calendar-shift-name"
                      onChange={(e) => set(i, { name: e.currentTarget.value })} />
                  </Table.Td>
                  <Table.Td>
                    <TextInput size="xs" w={140} value={s.caption} readOnly={readOnly} maxLength={200}
                      aria-label={t('calendars.shiftField', { field: t('calendars.shift.caption'), row })}
                      onChange={(e) => set(i, { caption: e.currentTarget.value })} />
                  </Table.Td>
                  <Table.Td>
                    <TimeInput size="xs" w={96} value={s.start} readOnly={readOnly} error={err(`shifts.${i}.start`)}
                      aria-label={t('calendars.shiftField', { field: t('calendars.shift.start'), row })} data-testid="keel-calendar-shift-start"
                      onChange={(e) => set(i, { start: e.currentTarget.value })} />
                  </Table.Td>
                  <Table.Td>
                    <Group gap={4} wrap="nowrap">
                      <TimeInput size="xs" w={96} value={s.end} readOnly={readOnly} error={err(`shifts.${i}.end`)}
                        aria-label={t('calendars.shiftField', { field: t('calendars.shift.end'), row })} data-testid="keel-calendar-shift-end"
                        onChange={(e) => set(i, { end: e.currentTarget.value })} />
                      {crossesMidnight(s) ? (
                        <Tooltip label={t('calendars.nextDayHint')}>
                          <Badge size="xs" variant="light" color="grape" radius="sm" tt="none" data-testid="keel-calendar-next-day">
                            {t('calendars.nextDay')}
                          </Badge>
                        </Tooltip>
                      ) : null}
                    </Group>
                  </Table.Td>
                  <Table.Td>
                    <DayChecks days={s.days} row={row} disabled={readOnly} error={!!errors[`shifts.${i}.days`]} testId="keel-calendar-shift-days"
                      onChange={(days) => set(i, { days })} />
                    {errors[`shifts.${i}.days`] ? <Text fz="xs" c="red">{t(errors[`shifts.${i}.days`] ?? '')}</Text> : null}
                  </Table.Td>
                  <Table.Td>
                    {readOnly ? null : (
                      <ActionIcon variant="subtle" color="gray" aria-label={t('calendars.removeShift', { row })} data-testid="keel-calendar-shift-remove"
                        onClick={() => onChange(shifts.filter((_, j) => j !== i))}>
                        <IconTrash size={14} />
                      </ActionIcon>
                    )}
                  </Table.Td>
                </Table.Tr>
              )
            })}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {shifts.length === 0 ? <Text fz="sm" c="dimmed">{t('calendars.noShifts')}</Text> : null}
      {errors.shifts ? <Text fz="xs" c="red">{t(errors.shifts, { max: MAX_SHIFTS })}</Text> : null}
      {readOnly ? null : (
        <Group>
          <Button size="xs" variant="subtle" leftSection={<IconPlus size={14} />} disabled={shifts.length >= MAX_SHIFTS}
            onClick={() => onChange([...shifts, newShift()])} data-testid="keel-calendar-shift-add">
            {t('calendars.addShift')}
          </Button>
        </Group>
      )}
    </Stack>
  )
}
