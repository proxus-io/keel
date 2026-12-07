import { ActionIcon, Button, Checkbox, Group, Stack, Table, Text, TextInput } from '@mantine/core'
import { DateInput } from '@mantine/dates'
import { IconPlus, IconTrash } from '@tabler/icons-react'
import { datePattern, parseDateText } from '../editors/localeFormats'
import { currentFormatLocale, t } from '../i18n/i18n'
import { MAX_HOLIDAYS, newHoliday, type HolidayForm } from './calendarModel'

export interface HolidayTableProps {
  holidays: HolidayForm[]
  onChange: (holidays: HolidayForm[]) => void
  errors: Record<string, string>
  readOnly: boolean
}

/** Holidays: date (in the formatting locale's pattern), name and "every year" (repeats the month and day). */
export function HolidayTable({ holidays, onChange, errors, readOnly }: HolidayTableProps) {
  const pattern = datePattern(currentFormatLocale())
  const set = (i: number, patch: Partial<HolidayForm>) => onChange(holidays.map((h, j) => (j === i ? { ...h, ...patch } : h)))
  const err = (key: string) => (errors[key] ? t(errors[key]) : undefined)
  return (
    <Stack gap={6}>
      {holidays.length > 0 ? (
        <Table verticalSpacing={4} data-testid="keel-calendar-holidays">
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('calendars.holiday.date')}</Table.Th>
              <Table.Th>{t('calendars.holiday.name')}</Table.Th>
              <Table.Th>{t('calendars.holiday.yearly')}</Table.Th>
              <Table.Th aria-label={t('calendars.holiday.remove')} />
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {holidays.map((h, i) => {
              const row = h.name || String(i + 1)
              return (
                <Table.Tr key={h.key} data-testid="keel-calendar-holiday" data-holiday={h.name}>
                  <Table.Td>
                    <DateInput size="xs" w={150} value={h.date || null} valueFormat={pattern} dateParser={(text) => parseDateText(text, pattern)}
                      readOnly={readOnly} error={err(`holidays.${i}.date`)} placeholder={pattern}
                      aria-label={t('calendars.holidayField', { field: t('calendars.holiday.date'), row })}
                      onChange={(v) => set(i, { date: v ?? '' })} />
                  </Table.Td>
                  <Table.Td>
                    <TextInput size="xs" w={200} value={h.name} readOnly={readOnly} maxLength={200} error={err(`holidays.${i}.name`)}
                      aria-label={t('calendars.holidayField', { field: t('calendars.holiday.name'), row })}
                      onChange={(e) => set(i, { name: e.currentTarget.value })} />
                  </Table.Td>
                  <Table.Td>
                    <Checkbox size="xs" checked={h.yearly} disabled={readOnly}
                      aria-label={t('calendars.holidayField', { field: t('calendars.holiday.yearly'), row })}
                      onChange={(e) => set(i, { yearly: e.currentTarget.checked })} />
                  </Table.Td>
                  <Table.Td>
                    {readOnly ? null : (
                      <ActionIcon variant="subtle" color="gray" aria-label={t('calendars.removeHoliday', { row })}
                        onClick={() => onChange(holidays.filter((_, j) => j !== i))}>
                        <IconTrash size={14} />
                      </ActionIcon>
                    )}
                  </Table.Td>
                </Table.Tr>
              )
            })}
          </Table.Tbody>
        </Table>
      ) : (
        <Text fz="sm" c="dimmed">{t('calendars.noHolidays')}</Text>
      )}
      {errors.holidays ? <Text fz="xs" c="red">{t(errors.holidays, { max: MAX_HOLIDAYS })}</Text> : null}
      {readOnly ? null : (
        <Group>
          <Button size="xs" variant="subtle" leftSection={<IconPlus size={14} />} disabled={holidays.length >= MAX_HOLIDAYS}
            onClick={() => onChange([...holidays, newHoliday()])} data-testid="keel-calendar-holiday-add">
            {t('calendars.addHoliday')}
          </Button>
        </Group>
      )}
    </Stack>
  )
}
