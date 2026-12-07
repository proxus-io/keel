import { Badge, Button, Group, Modal, SegmentedControl, Stack, Text, Textarea } from '@mantine/core'
import { IconAlertTriangle, IconBellRinging, IconInfoCircle } from '@tabler/icons-react'
import { useState } from 'react'
import { t } from '../i18n/i18n'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { useAlarmCommand } from './alarmHooks'
import { SHELVE_CHOICES, severityColor, stateColor, type Alarm, type AlarmSeverity, type AlarmState } from './alarmModel'

/** Severity icon (shape differs per severity, so color is never the only cue). */
export function SeverityIcon({ severity, size = 16 }: { severity: AlarmSeverity; size?: number }) {
  if (severity === 'critical') return <IconBellRinging size={size} aria-hidden />
  if (severity === 'warning') return <IconAlertTriangle size={size} aria-hidden />
  return <IconInfoCircle size={size} aria-hidden />
}

export function SeverityBadge({ severity }: { severity: AlarmSeverity }) {
  return (
    <Badge size="sm" radius="sm" color={severityColor(severity)} variant={severity === 'critical' ? 'filled' : 'light'}
      leftSection={<SeverityIcon severity={severity} size={12} />} className="keel-alarm-severity" data-severity={severity}>
      {t(`alarms.severity.${severity}`)}
    </Badge>
  )
}

export function StateBadge({ state, shelved }: { state: AlarmState; shelved?: boolean }) {
  return (
    <Group gap={4} wrap="nowrap">
      <Badge size="sm" radius="sm" variant="light" color={stateColor(state)} data-state={state}>{t(`alarms.state.${state}`)}</Badge>
      {shelved ? <Badge size="sm" radius="sm" variant="outline" color="gray">{t('alarms.shelvedBadge')}</Badge> : null}
    </Group>
  )
}

/** The scope object's name, or a masked placeholder (the caller cannot read its display member). */
export const scopeLabel = (alarm: Pick<Alarm, 'scopeName'>): string => alarm.scopeName ?? t('alarms.unnamedScope')

export type CommandDialog = { kind: 'ack' | 'shelve' | 'comment'; alarm: Alarm } | null

/**
 * The acknowledge (optional comment), shelve (duration + optional comment) and comment dialog. The test ids sit on the content
 * (Mantine renders the modal root with zero size).
 */
export function AlarmCommandModal({ dialog, onClose }: { dialog: CommandDialog; onClose: () => void }) {
  const command = useAlarmCommand()
  const [comment, setComment] = useState('')
  const [minutes, setMinutes] = useState<string>(String(SHELVE_CHOICES[1]))
  const kind = dialog?.kind ?? 'ack'
  const id = dialog?.alarm.id ?? ''
  const close = () => {
    setComment('')
    command.reset()
    onClose()
  }
  const submit = () => {
    const text = comment.trim() || null
    const done = { onSuccess: close }
    if (kind === 'ack') command.mutate({ kind: 'ack', id, comment: text }, done)
    else if (kind === 'shelve') command.mutate({ kind: 'shelve', id, minutes: Number(minutes), comment: text }, done)
    else if (text) command.mutate({ kind: 'comment', id, comment: text }, done)
  }
  const title = kind === 'ack' ? t('alarms.ackTitle') : kind === 'shelve' ? t('alarms.shelveTitle') : t('alarms.commentTitle')
  return (
    <Modal opened={dialog !== null} onClose={close} title={title} centered>
      <Stack gap="sm" data-testid="keel-alarm-dialog" data-kind={kind}>
        {dialog ? <Text fz="sm">{dialog.alarm.message}</Text> : null}
        {kind === 'shelve' ? (
          <SegmentedControl value={minutes} onChange={setMinutes} aria-label={t('alarms.shelveFor')} data-testid="keel-alarm-shelve-minutes"
            data={SHELVE_CHOICES.map((m) => ({ value: String(m), label: t(`alarms.minutes.${m}`) }))} />
        ) : null}
        <Textarea label={kind === 'comment' ? t('alarms.comment') : t('alarms.commentOptional')} value={comment} maxLength={1000} autosize minRows={2}
          onChange={(e) => setComment(e.currentTarget.value)} data-testid="keel-alarm-comment" data-autofocus />
        {command.error ? <ProblemAlert error={command.error} /> : null}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={close}>{t('common.cancel')}</Button>
          <Button onClick={submit} loading={command.isPending} disabled={kind === 'comment' && !comment.trim()} data-testid="keel-alarm-dialog-submit">
            {kind === 'ack' ? t('alarms.ack') : kind === 'shelve' ? t('alarms.shelve') : t('alarms.addComment')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}
