import { ActionIcon, Anchor, Box, Button, CloseButton, Group, Indicator, Popover, ScrollArea, Stack, Text, Tooltip } from '@mantine/core'
import { notifications as toasts } from '@mantine/notifications'
import { IconAlertTriangle, IconBellRinging, IconDownload, IconEye, IconFileSpreadsheet, IconStack2 } from '@tabler/icons-react'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { errorMessage } from '../api/client'
import { schedulesApi, useMarkNotifications, useNotifications, useScheduleInfo } from '../api/schedulesApi'
import type { NotificationItem, NotificationKind } from '../api/schedulesTypes'
import { useKeel } from '../context'
import { formatDateTime } from '../format'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { saveFile } from '../views/list/exportRequest'
import { fileAvailable, fileSize, unreadBadge } from './scheduleModel'

const ICONS: Record<NotificationKind, typeof IconBellRinging> = {
  report: IconFileSpreadsheet,
  alarm: IconAlertTriangle,
  objectSet: IconStack2,
  watch: IconEye,
  system: IconBellRinging,
}

/** One notification: title, body (plain text, formatted for the reader), time, the report file and a link to the object. */
function NotificationEntry({ item, onRead, onRemove }: { item: NotificationItem; onRead: () => void; onRemove: () => void }) {
  const { client } = useKeel()
  const [busy, setBusy] = useState(false)
  const Icon = ICONS[item.kind] ?? IconBellRinging
  const unread = item.readAt === null
  const download = async () => {
    if (!item.file) return
    setBusy(true)
    try {
      const { blob, fileName } = await schedulesApi(client).download(item.file.id, item.file.fileName)
      saveFile(blob, fileName)
      if (unread) onRead()
    } catch (e) {
      toasts.show({ color: 'red', title: t('notifications.downloadFailed'), message: errorMessage(e) })
    } finally {
      setBusy(false)
    }
  }
  return (
    <Box p={6} className="keel-alarm-item" data-testid="keel-notification-item" data-kind={item.kind} data-unread={unread ? 'true' : 'false'}>
      <Group gap="xs" wrap="nowrap" align="flex-start">
        <Box mt={2} c={unread ? 'var(--mantine-primary-color-filled)' : 'dimmed'}><Icon size={16} /></Box>
        <Stack gap={2} style={{ minWidth: 0, flex: 1 }}>
          <Text fz="sm" fw={unread ? 600 : 400} lineClamp={2}>{item.title}</Text>
          {item.body ? <Text fz="xs" c="dimmed" lineClamp={4} style={{ whiteSpace: 'pre-line' }}>{item.body}</Text> : null}
          <Group gap={8}>
            <Text fz="xs" c="dimmed">{formatDateTime(item.createdAt)}</Text>
            {item.file && fileAvailable(item) ? (
              <Button size="compact-xs" variant="subtle" leftSection={<IconDownload size={12} />} loading={busy}
                onClick={() => void download()} data-testid="keel-notification-download">
                {t('notifications.download', { size: fileSize(item.file.size) })}
              </Button>
            ) : item.file ? <Text fz="xs" c="dimmed">{t('notifications.expired')}</Text> : null}
            {item.link ? (
              <Anchor component={Link} to={paths.detail(item.link.entity, item.link.id)} fz="xs" onClick={onRead}>
                {t('notifications.open')}
              </Anchor>
            ) : null}
            {unread ? <Anchor component="button" fz="xs" onClick={onRead} data-testid="keel-notification-read">{t('notifications.markRead')}</Anchor> : null}
          </Group>
        </Stack>
        <CloseButton size="sm" aria-label={t('notifications.remove')} onClick={onRemove} />
      </Group>
    </Box>
  )
}

/**
 * The header's notification center for scheduled reports and subscriptions (next to the alarm bell; only when schedules are on): unread
 * count, the newest notifications (polled every minute), mark read, download of report files, a link to "My schedules".
 */
export function NotificationBell() {
  const info = useScheduleInfo()
  const list = useNotifications(info.isSuccess)
  const mark = useMarkNotifications()
  const [opened, setOpened] = useState(false)
  if (!info.isSuccess) return null
  const data = list.data
  const badge = unreadBadge(data?.unread)
  const label = badge ? t('notifications.bellUnread', { count: data?.unread ?? 0 }) : t('notifications.bell')
  return (
    <Popover opened={opened} onChange={setOpened} position="bottom-end" width={400} shadow="md" withinPortal>
      <Popover.Target>
        <Tooltip label={label} disabled={opened}>
          <Indicator label={badge} disabled={!badge} size={16} offset={4}>
            <ActionIcon variant="default" size="md" aria-label={label} aria-haspopup="dialog" aria-expanded={opened}
              onClick={() => setOpened((o) => !o)} data-testid="keel-notification-bell" data-unread={data?.unread ?? 0}>
              <IconBellRinging size={16} />
            </ActionIcon>
          </Indicator>
        </Tooltip>
      </Popover.Target>
      <Popover.Dropdown p="xs" role="dialog" aria-label={t('notifications.title')} data-testid="keel-notification-dropdown">
        <Text fw={600} fz="sm" mb={6}>{t('notifications.title')}</Text>
        {list.error ? <ProblemAlert error={list.error} /> : null}
        <ScrollArea.Autosize mah={420}>
          <Stack gap={2}>
            {(data?.items ?? []).map((n) => (
              <NotificationEntry key={n.id} item={n} onRead={() => mark.mutate({ ids: [n.id] })} onRemove={() => mark.mutate({ remove: n.id })} />
            ))}
            {data && data.items.length === 0 ? <Text fz="sm" c="dimmed" p={6} data-testid="keel-notification-none">{t('notifications.none')}</Text> : null}
          </Stack>
        </ScrollArea.Autosize>
        <Group justify="space-between" mt={6}>
          <Button variant="subtle" size="compact-sm" disabled={(data?.unread ?? 0) === 0} onClick={() => mark.mutate({ all: true })}
            data-testid="keel-notification-mark-all">
            {t('notifications.markAllRead')}
          </Button>
          <Anchor component={Link} to={paths.schedules()} fz="sm" onClick={() => setOpened(false)} data-testid="keel-notification-schedules-link">
            {t('schedules.nav')}
          </Anchor>
        </Group>
      </Popover.Dropdown>
    </Popover>
  )
}
