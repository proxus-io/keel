import { Alert, Button, Group, Modal, SegmentedControl, Stack, Switch, Text, TextInput } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useEffect, useState, useSyncExternalStore } from 'react'
import { errorMessage, KeelApiError } from '../api/client'
import { useScheduleInfo, useWriteSchedule } from '../api/schedulesApi'
import type { Recurrence, ScheduleFormat, ScheduleInfo } from '../api/schedulesTypes'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { RecipientsInput } from './RecipientsInput'
import { RecurrenceEditor } from './RecurrenceEditor'
import { claimDialogHost, closeScheduleDialog, scheduleDialogDraft, subscribeScheduleDialog } from './scheduleBus'
import { defaultRecurrence, formatsOf, MAX_NAME, recurrenceErrors, scheduleInput, sourceText, type ScheduleDraft } from './scheduleModel'

const FORMAT_LABELS: Record<ScheduleFormat, string> = { xlsx: 'Excel (.xlsx)', csv: 'CSV (.csv)', html: 'HTML' }

/** The form of one draft (keyed by the host, so a new draft starts with fresh state). */
function ScheduleForm({ draft, info, onClose }: { draft: ScheduleDraft; info: ScheduleInfo; onClose: () => void }) {
  const write = useWriteSchedule()
  const stored = draft.schedule
  const formats = formatsOf(draft.source)
  const [name, setName] = useState(draft.name.slice(0, MAX_NAME))
  const [format, setFormat] = useState<ScheduleFormat>(stored?.format ?? formats[0]!)
  const [recurrence, setRecurrence] = useState<Recurrence>(stored?.recurrence ?? defaultRecurrence(draft.kind, info.timeZone))
  const [recipients, setRecipients] = useState<string[]>(stored?.recipients ?? [])
  const [email, setEmail] = useState(stored?.email ?? info.mail)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [problem, setProblem] = useState<string | null>(null)
  const invalid = Object.keys(recurrenceErrors(recurrence)).length > 0 || name.trim().length === 0

  const save = async () => {
    setProblem(null)
    setErrors({})
    const input = scheduleInput(draft, { name, format, recurrence, recipients, email: info.mail && email, ownerId: stored?.ownerId })
    try {
      await write.mutateAsync(stored ? { kind: 'update', id: stored.id, version: stored.version, input } : { kind: 'create', input })
      notifications.show({ color: 'green', title: t('schedules.title'), message: t(stored ? 'schedules.updated' : 'schedules.created', { name: input.name }) })
      onClose()
    } catch (e) {
      if (e instanceof KeelApiError && e.problem?.errors) {
        setErrors(Object.fromEntries(Object.entries(e.problem.errors).map(([k, v]) => [k, (v as string[]).join(' ')])))
      }
      setProblem(e instanceof KeelApiError && e.isConcurrencyConflict ? t('schedules.stale') : errorMessage(e))
    }
  }

  return (
    <Stack gap="sm">
      <Text fz="sm" c="dimmed" data-testid="keel-schedule-source">{sourceText(draft.source)}</Text>
      <TextInput label={t('schedules.name')} value={name} maxLength={MAX_NAME} required error={errors.name}
        onChange={(e) => setName(e.currentTarget.value)} data-testid="keel-schedule-name" />
      {formats.length > 1 ? (
        <Stack gap={4}>
          <Text fz="sm" fw={500}>{t('schedules.format')}</Text>
          <SegmentedControl data={formats.map((f) => ({ value: f, label: FORMAT_LABELS[f] }))} value={format}
            onChange={(f) => setFormat(f as ScheduleFormat)} data-testid="keel-schedule-format" />
        </Stack>
      ) : null}
      <RecurrenceEditor kind={draft.kind} value={recurrence} onChange={setRecurrence} timeZone={info.timeZone} calendars={info.calendars} />
      {errors.recurrence ? <Text fz="xs" c="red">{errors.recurrence}</Text> : null}
      <RecipientsInput value={recipients} onChange={setRecipients} max={info.maxRecipients} ownerId={stored?.ownerId} />
      {errors.recipients ? <Text fz="xs" c="red">{errors.recipients}</Text> : null}
      {info.mail ? (
        <Switch label={t('schedules.email')} description={t('schedules.emailHint')} checked={email}
          onChange={(e) => setEmail(e.currentTarget.checked)} data-testid="keel-schedule-email" />
      ) : (
        <Text fz="xs" c="dimmed">{t('schedules.inAppOnly')}</Text>
      )}
      {errors.source ? <Alert color="red" variant="light">{errors.source}</Alert> : null}
      {problem ? <Alert color="red" variant="light" data-testid="keel-schedule-problem">{problem}</Alert> : null}
      <Group justify="flex-end">
        <Button variant="default" onClick={onClose}>{t('common.cancel')}</Button>
        <Button onClick={() => void save()} loading={write.isPending} disabled={invalid} data-testid="keel-schedule-save">
          {stored ? t('common.save') : t(draft.kind === 'subscription' ? 'schedules.subscribe' : 'schedules.create')}
        </Button>
      </Group>
    </Stack>
  )
}

/**
 * The schedule dialog (mounted once by the shell): "Schedule…" and "Notify me…" entries anywhere call {@link openScheduleDialog} with a
 * draft (what, kind, suggested name); the user picks the format, recurrence in an explicit zone (default: their anchor zone), further
 * recipients and e-mail delivery. The server re-checks permissions at every run, as the owner.
 */
export function ScheduleDialogHost() {
  const draft = useSyncExternalStore(subscribeScheduleDialog, scheduleDialogDraft, () => null)
  const { readOnly } = useKeel()
  const info = useScheduleInfo()
  // Several hosts may be mounted (the shell's and a page's own): only the first one renders the dialog.
  const [primary, setPrimary] = useState(false)
  useEffect(() => claimDialogHost(setPrimary), [])
  if (!draft || !primary) return null
  const title = draft.schedule
    ? t('schedules.editTitle')
    : t(draft.kind === 'subscription' ? 'schedules.subscribeTitle' : 'schedules.scheduleTitle')
  return (
    <Modal opened onClose={closeScheduleDialog} title={title} size="lg" data-testid="keel-schedule-dialog">
      {readOnly ? <Alert color="yellow">{t('schedules.readOnly')}</Alert> : null}
      {info.error ? <Alert color="red">{errorMessage(info.error)}</Alert> : null}
      {info.data && !readOnly ? (
        <ScheduleForm key={draft.schedule?.id ?? JSON.stringify(draft.source)} draft={draft} info={info.data} onClose={closeScheduleDialog} />
      ) : null}
    </Modal>
  )
}
