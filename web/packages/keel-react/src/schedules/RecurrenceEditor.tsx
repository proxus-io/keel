import { Checkbox, Chip, Group, NumberInput, Select, Stack, Text, TextInput } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useQuery } from '@tanstack/react-query'
import { schedulesApi } from '../api/schedulesApi'
import type { Recurrence, RecurrenceType, ScheduleKind, WeekDay } from '../api/schedulesTypes'
import { WEEK_DAYS } from '../api/schedulesTypes'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { timeZoneOptions } from '../settings/RegionalControls'
import { changeRecurrenceType, MAX_INTERVAL, MIN_INTERVAL, recurrenceErrors, recurrenceTypes, runTime, weekDayName } from './scheduleModel'

export interface RecurrenceEditorProps {
  kind: ScheduleKind
  value: Recurrence
  onChange: (next: Recurrence) => void
  /** Default zone (the caller's anchor zone). */
  timeZone: string
  calendars: readonly string[]
}

/** The zone list (offsets), with an unlisted stored zone kept selectable. */
const zoneData = (zone: string) => {
  const options = timeZoneOptions()
  return options.some((o) => o.value === zone) ? options : [{ value: zone, label: zone }, ...options]
}

/** The next runs of a recurrence (server-computed with the DST rules), refreshed while the user edits. */
function NextRuns({ recurrence }: { recurrence: Recurrence }) {
  const { client } = useKeel()
  const [debounced] = useDebouncedValue(recurrence, 300)
  const valid = Object.keys(recurrenceErrors(debounced)).length === 0
  const runs = useQuery({
    queryKey: ['keel', 'schedules', 'next-runs', JSON.stringify(debounced)],
    queryFn: ({ signal }) => schedulesApi(client).nextRuns(debounced, signal),
    enabled: valid,
    staleTime: 60_000,
    retry: false,
  })
  if (!valid || !runs.data) return null
  return (
    <Stack gap={2} data-testid="keel-schedule-next-runs">
      <Text fz="xs" c="dimmed">{t('schedules.nextRuns', { zone: runs.data.timeZone })}</Text>
      {runs.data.runs.map((r) => <Text key={r} fz="xs">{runTime(r, runs.data.timeZone)}</Text>)}
    </Stack>
  )
}

/** Recurrence: type, wall time, days, interval or work calendar, and the IANA zone the wall times are read in. */
export function RecurrenceEditor({ kind, value, onChange, timeZone, calendars }: RecurrenceEditorProps) {
  const errors = recurrenceErrors(value)
  const zone = 'timeZone' in value ? (value.timeZone ?? timeZone) : null
  const set = (patch: Partial<Recurrence>) => onChange({ ...value, ...patch } as Recurrence)
  return (
    <Stack gap="xs">
      <Select
        label={t('schedules.recurrence')}
        data={recurrenceTypes(kind).map((type) => ({ value: type, label: t(`schedules.rec.${type}`) }))}
        value={value.type}
        onChange={(type) => type && onChange(changeRecurrenceType(value, type as RecurrenceType, timeZone))}
        allowDeselect={false}
        data-testid="keel-schedule-recurrence"
      />
      {value.type === 'weekly' ? (
        <Chip.Group multiple value={value.days} onChange={(days) => set({ days: days as WeekDay[] })}>
          <Group gap={4} data-testid="keel-schedule-days">
            {WEEK_DAYS.map((d) => <Chip key={d} value={d} size="xs">{weekDayName(d)}</Chip>)}
          </Group>
        </Chip.Group>
      ) : null}
      {errors.days ? <Text fz="xs" c="red">{errors.days}</Text> : null}
      <Group gap="xs" align="flex-start">
        {'time' in value ? (
          <TextInput label={t('schedules.time')} type="time" w={120} value={value.time} error={errors.time}
            onChange={(e) => set({ time: e.currentTarget.value })} data-testid="keel-schedule-time" />
        ) : null}
        {value.type === 'monthly' ? (
          <NumberInput label={t('schedules.dayOfMonth')} description={t('schedules.dayOfMonthHint')} w={160} min={1} max={31}
            value={value.day} error={errors.day} onChange={(v) => set({ day: Number(v) })} />
        ) : null}
        {value.type === 'interval' ? (
          <NumberInput label={t('schedules.everyMinutes')} w={180} min={MIN_INTERVAL} max={MAX_INTERVAL} step={5}
            value={value.minutes} error={errors.minutes} onChange={(v) => set({ minutes: Number(v) })} data-testid="keel-schedule-minutes" />
        ) : null}
        {value.type === 'productionDay' || value.type === 'shiftEnd' ? (
          <Select label={t('schedules.calendar')} w={200} clearable placeholder={t('schedules.rec.defaultCalendar')}
            data={[...calendars]} value={value.calendar ?? null} onChange={(c) => set({ calendar: c ?? undefined })} />
        ) : null}
        {value.type === 'shiftEnd' ? (
          <TextInput label={t('schedules.shift')} w={160} placeholder={t('schedules.anyShift')} value={value.shift ?? ''}
            onChange={(e) => set({ shift: e.currentTarget.value.trim() || undefined })} />
        ) : null}
      </Group>
      {value.type === 'productionDay' ? (
        <Checkbox label={t('schedules.workingDaysOnly')} checked={value.workingDaysOnly !== false}
          onChange={(e) => set({ workingDaysOnly: e.currentTarget.checked })} />
      ) : null}
      {zone !== null ? (
        <Select label={t('schedules.timeZone')} description={zone === timeZone ? t('schedules.timeZoneMine') : undefined} searchable
          limit={400} allowDeselect={false} value={zone} onChange={(z) => set({ timeZone: z ?? timeZone })}
          data={zoneData(zone)} nothingFoundMessage={t('common.noMatches')} data-testid="keel-schedule-zone" />
      ) : null}
      <NextRuns recurrence={value} />
    </Stack>
  )
}
