import { Alert, Button, Checkbox, Divider, Group, Modal, Stack, Text, TextInput, Title } from '@mantine/core'
import { TimeInput } from '@mantine/dates'
import { notifications } from '@mantine/notifications'
import { useState } from 'react'
import { KeelApiError } from '../api/client'
import { useCalendars, useWriteCalendar } from '../api/calendarsApi'
import type { WorkCalendar } from '../api/calendarTypes'
import { t } from '../i18n/i18n'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { toDefinition, toForm, validateForm, type CalendarForm } from './calendarModel'
import { HolidayTable } from './HolidayTable'
import { DayChecks, ShiftGrid } from './ShiftGrid'

export interface CalendarEditorDialogProps {
  /** The calendar to edit; `null` with `opened` creates a new one. */
  calendar: WorkCalendar | null
  opened: boolean
  onClose: () => void
  /** Show only (the caller may not manage calendars). */
  readOnly?: boolean
}

/** Creates or edits a work calendar (name, caption, production-day start, shifts, working days, holidays); saves with If-Match. */
export function CalendarEditorDialog({ calendar, opened, onClose, readOnly = false }: CalendarEditorDialogProps) {
  const title = calendar ? t(readOnly ? 'calendars.viewTitle' : 'calendars.editTitle', { caption: calendar.caption || calendar.name }) : t('calendars.newTitle')
  return (
    <Modal opened={opened} onClose={onClose} title={title} size="80rem">
      {opened ? <EditorBody key={calendar ? `${calendar.id}:${calendar.version}` : 'new'} calendar={calendar} onClose={onClose} readOnly={readOnly} /> : null}
    </Modal>
  )
}

function EditorBody({ calendar, onClose, readOnly }: { calendar: WorkCalendar | null; onClose: () => void; readOnly: boolean }) {
  const [base, setBase] = useState<WorkCalendar | null>(calendar)
  const [form, setForm] = useState<CalendarForm>(() => toForm(calendar))
  const [tried, setTried] = useState(false)
  const [conflict, setConflict] = useState(false)
  const write = useWriteCalendar()
  const list = useCalendars(false)
  const isNew = base === null
  const errors = tried ? validateForm(form, isNew) : {}
  const err = (key: string) => (errors[key] ? t(errors[key]) : undefined)
  const patch = (next: Partial<CalendarForm>) => setForm((f) => ({ ...f, ...next }))

  const reload = async () => {
    const id = base?.id
    const fresh = (await list.refetch()).data?.items.find((c) => c.id === id) ?? null
    if (fresh) {
      setBase(fresh)
      setForm(toForm(fresh))
    }
    setConflict(false)
    write.reset()
  }

  const save = () => {
    setTried(true)
    if (Object.keys(validateForm(form, isNew)).length > 0) return
    const definition = toDefinition(form)
    const caption = form.caption.trim()
    const done = {
      onSuccess: () => {
        notifications.show({ color: 'green', title: t(isNew ? 'calendars.created' : 'calendars.saved'), message: caption || form.name })
        onClose()
      },
      onError: (error: unknown) => {
        if (error instanceof KeelApiError && error.status === 409) setConflict(true)
      },
    }
    if (base === null) write.mutate({ kind: 'create', input: { name: form.name.trim(), caption, definition } }, done)
    else write.mutate({ kind: 'update', id: base.id, version: base.version, input: { caption, definition } }, done)
  }

  return (
    <Stack gap="sm" data-testid="keel-calendar-editor" data-calendar={base?.name ?? ''}>
      {conflict ? (
        <Alert color="orange" variant="light" title={t('calendars.conflictTitle')} role="alert" data-testid="keel-calendar-conflict">
          <Text fz="sm">{t('calendars.conflictDetail')}</Text>
          <Button size="xs" mt="xs" variant="default" onClick={() => void reload()} data-testid="keel-calendar-reload">{t('common.reload')}</Button>
        </Alert>
      ) : write.error ? (
        <ProblemAlert error={write.error} />
      ) : null}
      <Group gap="sm" align="flex-start" wrap="wrap">
        <TextInput label={t('calendars.field.name')} value={form.name} readOnly={!isNew || readOnly} required={isNew} maxLength={64} w={220}
          description={isNew ? t('calendars.field.nameHint') : undefined} error={err('name')} data-testid="keel-calendar-name"
          onChange={(e) => patch({ name: e.currentTarget.value })} />
        <TextInput label={t('calendars.field.caption')} value={form.caption} readOnly={readOnly} maxLength={200} w={280}
          data-testid="keel-calendar-caption" onChange={(e) => patch({ caption: e.currentTarget.value })} />
        <TimeInput label={t('calendars.field.dayStart')} value={form.productionDayStart} readOnly={readOnly} w={160}
          description={t('calendars.field.dayStartHint')} error={err('productionDayStart')} data-testid="keel-calendar-day-start"
          onChange={(e) => patch({ productionDayStart: e.currentTarget.value })} />
      </Group>
      <Divider />
      <Title order={3} fz="sm">{t('calendars.shifts')}</Title>
      <ShiftGrid shifts={form.shifts} onChange={(shifts) => patch({ shifts })} errors={errors} readOnly={readOnly} />
      <Divider />
      <Title order={3} fz="sm">{t('calendars.workingDays')}</Title>
      <Group gap="md" align="center" wrap="wrap">
        <Checkbox size="xs" label={t('calendars.workingDaysAuto')} checked={form.workingDaysAuto} disabled={readOnly}
          data-testid="keel-calendar-working-auto" onChange={(e) => patch({ workingDaysAuto: e.currentTarget.checked })} />
        {form.workingDaysAuto ? null : (
          <DayChecks days={form.workingDays} row={t('calendars.workingDays')} disabled={readOnly} error={!!errors.workingDays}
            testId="keel-calendar-working-days" onChange={(workingDays) => patch({ workingDays })} />
        )}
      </Group>
      {errors.workingDays ? <Text fz="xs" c="red">{t(errors.workingDays)}</Text> : null}
      <Divider />
      <Title order={3} fz="sm">{t('calendars.holidays')}</Title>
      <HolidayTable holidays={form.holidays} onChange={(holidays) => patch({ holidays })} errors={errors} readOnly={readOnly} />
      {tried && Object.keys(errors).length > 0 ? <Text fz="sm" c="red" role="alert">{t('calendars.fixErrors')}</Text> : null}
      <Group justify="flex-end" gap="xs">
        <Button variant="default" onClick={onClose}>{readOnly ? t('common.close') : t('common.cancel')}</Button>
        {readOnly ? null : (
          <Button onClick={save} loading={write.isPending} disabled={conflict} data-testid="keel-calendar-save">{t('common.save')}</Button>
        )}
      </Group>
    </Stack>
  )
}
