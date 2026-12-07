import { ActionIcon, Badge, Button, Group, Loader, Modal, Stack, Table, Text, Title, Tooltip, VisuallyHidden } from '@mantine/core'
import { IconEye, IconPencil, IconPlus, IconTrash } from '@tabler/icons-react'
import { useState } from 'react'
import { errorMessage, KeelApiError } from '../api/client'
import { useCalendars, useWriteCalendar } from '../api/calendarsApi'
import type { WorkCalendar } from '../api/calendarTypes'
import { useKeel } from '../context'
import { formatDateTime } from '../format'
import { t } from '../i18n/i18n'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { CalendarEditorDialog } from './CalendarEditorDialog'
import { shiftSummary } from './calendarModel'

/** "Early 06:00–14:00 · Night 22:00–06:00 (+1)". */
export const shiftsText = (calendar: Pick<WorkCalendar, 'definition'>): string =>
  shiftSummary(calendar.definition)
    .map((s) => `${s.name} ${s.start}–${s.end}${s.nextDay ? ` (${t('calendars.nextDay')})` : ''}`)
    .join(' · ')

/** `/_keel/calendars`: the tenant's work calendars; managers create, edit and delete them (everyone else reads). */
export function CalendarsPage() {
  const list = useCalendars()
  const { readOnly: appReadOnly } = useKeel()
  const [editing, setEditing] = useState<{ calendar: WorkCalendar | null } | null>(null)
  const [deleting, setDeleting] = useState<WorkCalendar | null>(null)
  const canManage = !!list.data?.canManage && !appReadOnly
  const items = [...(list.data?.items ?? [])].sort((a, b) => (a.caption || a.name).localeCompare(b.caption || b.name))
  return (
    <Stack gap="md" p="md" data-testid="keel-calendars">
      <Group justify="space-between" align="flex-start">
        <Stack gap={4}>
          <Title order={1} fz="lg" fw={650}>{t('calendars.title')}</Title>
          <Text c="dimmed" fz="sm" maw={760}>{t('calendars.intro')}</Text>
        </Stack>
        {canManage ? (
          <Button size="xs" leftSection={<IconPlus size={14} />} onClick={() => setEditing({ calendar: null })} data-testid="keel-calendar-new">
            {t('calendars.new')}
          </Button>
        ) : null}
      </Group>
      {list.isLoading ? (
        <Group justify="center" mt="xl"><Loader size="sm" aria-label={t('common.loading')} /></Group>
      ) : list.error ? (
        <ProblemAlert error={list.error} onRetry={() => void list.refetch()} />
      ) : items.length === 0 ? (
        <Text c="dimmed" fz="sm" data-testid="keel-calendars-empty">{t('calendars.empty')}</Text>
      ) : (
        <Table striped highlightOnHover verticalSpacing="xs">
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('calendars.col.caption')}</Table.Th>
              <Table.Th>{t('calendars.col.dayStart')}</Table.Th>
              <Table.Th>{t('calendars.col.shifts')}</Table.Th>
              <Table.Th ta="right">{t('calendars.col.holidays')}</Table.Th>
              <Table.Th>{t('calendars.col.updated')}</Table.Th>
              <Table.Th><VisuallyHidden>{t('calendars.col.actions')}</VisuallyHidden></Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {items.map((c) => (
              <Table.Tr key={c.id} data-testid="keel-calendar-row" data-calendar={c.name}>
                <Table.Td>
                  <Stack gap={0}>
                    <Text fz="sm" fw={500}>{c.caption || c.name}</Text>
                    <Text c="dimmed" fz="xs" ff="monospace">{c.name}</Text>
                  </Stack>
                </Table.Td>
                <Table.Td>{c.definition.productionDayStart ?? '00:00'}</Table.Td>
                <Table.Td><Text fz="sm">{shiftsText(c) || '–'}</Text></Table.Td>
                <Table.Td ta="right">{c.definition.holidays?.length ?? 0}</Table.Td>
                <Table.Td><Text fz="xs" c="dimmed">{c.updatedAt ? formatDateTime(c.updatedAt) : ''}</Text></Table.Td>
                <Table.Td>
                  <Group gap={4} justify="flex-end" wrap="nowrap">
                    <Tooltip label={canManage ? t('calendars.edit') : t('calendars.view')}>
                      <ActionIcon variant="subtle" aria-label={canManage ? t('calendars.edit') : t('calendars.view')} data-testid="keel-calendar-edit"
                        onClick={() => setEditing({ calendar: c })}>
                        {canManage ? <IconPencil size={14} /> : <IconEye size={14} />}
                      </ActionIcon>
                    </Tooltip>
                    {canManage ? (
                      <Tooltip label={t('calendars.delete')}>
                        <ActionIcon variant="subtle" color="red" aria-label={t('calendars.delete')} data-testid="keel-calendar-delete" onClick={() => setDeleting(c)}>
                          <IconTrash size={14} />
                        </ActionIcon>
                      </Tooltip>
                    ) : null}
                  </Group>
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      )}
      <CalendarEditorDialog calendar={editing?.calendar ?? null} opened={editing !== null} readOnly={!canManage} onClose={() => setEditing(null)} />
      <DeleteDialog calendar={deleting} onClose={() => setDeleting(null)} />
    </Stack>
  )
}

function DeleteDialog({ calendar, onClose }: { calendar: WorkCalendar | null; onClose: () => void }) {
  const write = useWriteCalendar()
  const id = calendar?.id
  const version = calendar?.version
  const caption = calendar ? calendar.caption || calendar.name : ''
  const stale = write.error instanceof KeelApiError && write.error.status === 409
  const close = () => {
    write.reset()
    onClose()
  }
  return (
    <Modal opened={calendar !== null} onClose={close} title={t('calendars.deleteTitle')} centered>
      <Stack gap="md" data-testid="keel-calendar-delete-dialog">
        <Text fz="sm">{t('calendars.deleteConfirm', { caption })}</Text>
        {write.error ? <Text c="red" fz="sm" role="alert">{stale ? t('calendars.conflictDetail') : errorMessage(write.error)}</Text> : null}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={close}>{t('common.cancel')}</Button>
          <Button color="red" loading={write.isPending} data-testid="keel-calendar-delete-confirm"
            onClick={() => {
              if (id === undefined || version === undefined) return
              write.mutate({ kind: 'delete', id, version }, { onSuccess: close })
            }}>
            {t('calendars.delete')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}

/** A compact badge of a calendar name (detail panels, lists). */
export function CalendarBadge({ name }: { name: string }) {
  return <Badge variant="light" radius="sm" tt="none" data-testid="keel-calendar-badge">{name}</Badge>
}
