import { ActionIcon, Badge, Button, Group, Loader, Menu, Modal, Stack, Table, Tabs, Text, Title, Tooltip, VisuallyHidden } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconBellPlus, IconDots, IconPencil, IconPlayerPause, IconPlayerPlay, IconRefresh, IconTrash } from '@tabler/icons-react'
import { useState } from 'react'
import { errorMessage } from '../api/client'
import { useMeta } from '../api/hooks'
import { useRunSchedule, useScheduleInfo, useSchedules, useWriteSchedule } from '../api/schedulesApi'
import type { Schedule } from '../api/schedulesTypes'
import { viewerZone } from '../calendar/siteTime'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { openScheduleDialog } from './scheduleBus'
import { alarmsDraft, draftOf, recurrenceText, runTime, scheduleStatus, scheduleZone, sourceText } from './scheduleModel'

/** Run now / pause / resume / edit / delete of one schedule (owner or administrator; never under view-as). */
function RowActions({ schedule, onDelete }: { schedule: Schedule; onDelete: () => void }) {
  const run = useRunSchedule()
  const write = useWriteSchedule()
  const paused = !schedule.enabled || schedule.pausedReason !== null
  const runNow = async () => {
    try {
      const result = await run.mutateAsync(schedule.id)
      notifications.show({
        color: result.status === 'failed' ? 'red' : result.status === 'ok' ? 'green' : 'yellow',
        title: schedule.name,
        message: result.message ?? t(`schedules.runResult.${result.status}`, { count: result.notifications }),
      })
    } catch (e) {
      notifications.show({ color: 'red', title: schedule.name, message: errorMessage(e) })
    }
  }
  const toggle = () =>
    write.mutate({ kind: paused ? 'resume' : 'pause', id: schedule.id }, {
      onError: (e) => notifications.show({ color: 'red', title: schedule.name, message: errorMessage(e) }),
    })
  return (
    <Group gap={4} justify="flex-end" wrap="nowrap">
      <Tooltip label={t('schedules.runNow')}>
        <ActionIcon variant="subtle" aria-label={t('schedules.runNow')} loading={run.isPending} onClick={() => void runNow()}
          data-testid="keel-schedule-run">
          <IconRefresh size={16} />
        </ActionIcon>
      </Tooltip>
      <Menu position="bottom-end" shadow="md">
        <Menu.Target>
          <ActionIcon variant="subtle" aria-label={t('schedules.more')} data-testid="keel-schedule-more"><IconDots size={16} /></ActionIcon>
        </Menu.Target>
        <Menu.Dropdown>
          <Menu.Item leftSection={paused ? <IconPlayerPlay size={14} /> : <IconPlayerPause size={14} />} onClick={toggle}
            data-testid={paused ? 'keel-schedule-resume' : 'keel-schedule-pause'}>
            {t(paused ? 'schedules.resume' : 'schedules.pause')}
          </Menu.Item>
          {schedule.canEdit ? (
            <Menu.Item leftSection={<IconPencil size={14} />} onClick={() => openScheduleDialog(draftOf(schedule))} data-testid="keel-schedule-edit">
              {t('schedules.edit')}
            </Menu.Item>
          ) : null}
          <Menu.Item color="red" leftSection={<IconTrash size={14} />} onClick={onDelete} data-testid="keel-schedule-delete">
            {t('common.delete')}
          </Menu.Item>
        </Menu.Dropdown>
      </Menu>
    </Group>
  )
}

/** The schedules table (mine, or the organization's for administrators). */
export function ScheduleTable({ scope, showOwner }: { scope: 'mine' | 'tenant'; showOwner?: boolean }) {
  const list = useSchedules(scope)
  const meta = useMeta()
  const { readOnly } = useKeel()
  const write = useWriteSchedule()
  const [deleting, setDeleting] = useState<Schedule | null>(null)
  const viewer = viewerZone()
  const caption = (entity: string) => meta.data?.entities.find((e) => e.id === entity)?.caption ?? entity
  if (list.isLoading) return <Group justify="center" mt="xl"><Loader size="sm" aria-label={t('common.loading')} /></Group>
  if (list.error) return <ProblemAlert error={list.error} onRetry={() => void list.refetch()} />
  const items = list.data?.items ?? []
  if (items.length === 0) return <Text c="dimmed" fz="sm" data-testid="keel-schedules-empty">{t('schedules.empty')}</Text>
  return (
    <>
      <Table striped highlightOnHover verticalSpacing="xs" data-testid={`keel-schedules-${scope}`}>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>{t('schedules.col.name')}</Table.Th>
            <Table.Th>{t('schedules.col.what')}</Table.Th>
            <Table.Th>{t('schedules.col.when')}</Table.Th>
            {showOwner ? <Table.Th>{t('schedules.col.owner')}</Table.Th> : null}
            <Table.Th>{t('schedules.col.next')}</Table.Th>
            <Table.Th>{t('schedules.col.last')}</Table.Th>
            <Table.Th>{t('schedules.col.status')}</Table.Th>
            <Table.Th><VisuallyHidden>{t('schedules.col.actions')}</VisuallyHidden></Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {items.map((s) => {
            const zone = scheduleZone(s.recurrence, viewer)
            const status = scheduleStatus(s)
            return (
              <Table.Tr key={s.id} data-testid="keel-schedule-row" data-schedule-id={s.id}>
                <Table.Td>
                  <Text fz="sm" fw={500}>{s.name}</Text>
                  <Badge size="xs" variant="light" color={s.kind === 'report' ? 'blue' : 'grape'}>{t(`schedules.kind.${s.kind}`)}</Badge>
                </Table.Td>
                <Table.Td><Text fz="sm">{sourceText(s.source, caption)}</Text></Table.Td>
                <Table.Td><Text fz="sm">{recurrenceText(s.recurrence)}</Text></Table.Td>
                {showOwner ? <Table.Td><Text fz="sm">{s.ownerName}</Text></Table.Td> : null}
                <Table.Td><Text fz="sm">{runTime(s.nextRunAt, zone)}</Text></Table.Td>
                <Table.Td><Text fz="sm">{runTime(s.lastRunAt, zone)}</Text></Table.Td>
                <Table.Td>
                  <Tooltip label={s.lastMessage ?? ''} disabled={!s.lastMessage}>
                    <Badge size="sm" variant="light" color={status.color} data-testid="keel-schedule-status">{t(status.key)}</Badge>
                  </Tooltip>
                </Table.Td>
                <Table.Td>{readOnly ? null : <RowActions schedule={s} onDelete={() => setDeleting(s)} />}</Table.Td>
              </Table.Tr>
            )
          })}
        </Table.Tbody>
      </Table>
      <Modal opened={deleting !== null} onClose={() => setDeleting(null)} title={t('schedules.deleteTitle')}>
        <Stack gap="sm">
          <Text fz="sm">{t('schedules.deleteConfirm', { name: deleting?.name ?? '' })}</Text>
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setDeleting(null)}>{t('common.cancel')}</Button>
            <Button color="red" loading={write.isPending} data-testid="keel-schedule-delete-confirm"
              onClick={() => deleting && write.mutate({ kind: 'delete', id: deleting.id }, {
                onSuccess: () => setDeleting(null),
                onError: (e) => notifications.show({ color: 'red', title: deleting.name, message: errorMessage(e) }),
              })}>
              {t('common.delete')}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </>
  )
}

/** `/_keel/schedules`: the caller's scheduled reports and subscriptions and, for administrators, every schedule of the organization. */
export function SchedulesPage() {
  const info = useScheduleInfo()
  const { readOnly } = useKeel()
  const [tab, setTab] = useState<string | null>('mine')
  if (info.isLoading) return <Group justify="center" mt="xl"><Loader size="sm" aria-label={t('common.loading')} /></Group>
  if (info.error) return <ProblemAlert error={info.error} />
  return (
    <Stack gap="md" p="md" data-testid="keel-schedules">
      <Group justify="space-between" align="flex-start">
        <Stack gap={4}>
          <Title order={1} fz="lg" fw={650}>{t('schedules.title')}</Title>
          <Text c="dimmed" fz="sm" maw={760}>{t('schedules.intro')}</Text>
        </Stack>
        {info.data?.canCreate && !readOnly ? (
          <Button size="xs" variant="default" leftSection={<IconBellPlus size={14} />} onClick={() => openScheduleDialog(alarmsDraft('critical'))}
            data-testid="keel-schedules-alarm-subscribe">
            {t('schedules.notifyAlarms')}
          </Button>
        ) : null}
      </Group>
      {info.data?.canAdmin ? (
        <Tabs value={tab} onChange={setTab} keepMounted={false}>
          <Tabs.List>
            <Tabs.Tab value="mine" data-testid="keel-schedules-tab-mine">{t('schedules.tab.mine')}</Tabs.Tab>
            <Tabs.Tab value="tenant" data-testid="keel-schedules-tab-tenant">{t('schedules.tab.tenant')}</Tabs.Tab>
          </Tabs.List>
          <Tabs.Panel value="mine" pt="sm"><ScheduleTable scope="mine" /></Tabs.Panel>
          <Tabs.Panel value="tenant" pt="sm"><ScheduleTable scope="tenant" showOwner /></Tabs.Panel>
        </Tabs>
      ) : (
        <ScheduleTable scope="mine" />
      )}
    </Stack>
  )
}
