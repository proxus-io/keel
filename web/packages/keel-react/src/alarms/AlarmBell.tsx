import { ActionIcon, Anchor, Badge, Box, Button, Group, Indicator, Popover, ScrollArea, Stack, Text, Tooltip, UnstyledButton } from '@mantine/core'
import { useReducedMotion } from '@mantine/hooks'
import { IconBell } from '@tabler/icons-react'
import { Link, useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { formatAlarmTime } from '../calendar/siteTime'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { SeverityIcon, scopeLabel } from './AlarmBits'
import { useAlarmSummary, useAlarmsMeta, useMarkAlarmsSeen } from './alarmHooks'
import { badgeText, severityColor } from './alarmModel'

/**
 * The notification center in the header (only when the caller can see alarm rules): a bell with the number of unread open alarms (live),
 * a dropdown with the newest open alarms and "Mark all read"; opening it marks them read. Each entry opens the alarm in the console.
 */
export function AlarmBell() {
  const meta = useAlarmsMeta()
  const summary = useAlarmSummary(meta !== undefined)
  const seen = useMarkAlarmsSeen()
  const navigate = useNavigate()
  const reduced = useReducedMotion()
  const [opened, setOpened] = useState(false)
  if (!meta) return null
  const data = summary.data
  const badge = badgeText(data)
  const label = badge ? t('alarms.bellUnread', { count: data?.unread ?? 0 }) : t('alarms.bell')
  const critical = (data?.critical ?? 0) > 0
  const toggle = () => {
    const next = !opened
    setOpened(next)
    if (next && (data?.unread ?? 0) > 0) seen.mutate()
  }
  const open = (id: string) => {
    setOpened(false)
    void navigate({ to: paths.alarms({ alarm: id }) })
  }
  return (
    <Popover opened={opened} onChange={setOpened} position="bottom-end" width={380} shadow="md" withinPortal>
      <Popover.Target>
        <Tooltip label={label} disabled={opened}>
          <Indicator label={badge} disabled={!badge} size={16} color={critical ? 'red' : 'orange'} offset={4}
            processing={critical && !reduced} className="keel-alarm-indicator">
            <ActionIcon variant="default" size="md" aria-label={label} aria-haspopup="dialog" aria-expanded={opened} onClick={toggle}
              data-testid="keel-alarm-bell" data-unread={data?.unread ?? 0}>
              <IconBell size={16} />
            </ActionIcon>
          </Indicator>
        </Tooltip>
      </Popover.Target>
      <Popover.Dropdown p="xs" data-testid="keel-alarm-dropdown" role="dialog" aria-label={t('alarms.title')}>
        <Group justify="space-between" mb={6}>
          <Text fw={600} fz="sm">{t('alarms.title')}</Text>
          <Group gap={4}>
            <Badge size="sm" variant="light" color="red">{t('alarms.countActive', { count: data?.active ?? 0 })}</Badge>
            {(data?.shelved ?? 0) > 0 ? <Badge size="sm" variant="outline" color="gray">{t('alarms.countShelved', { count: data?.shelved ?? 0 })}</Badge> : null}
          </Group>
        </Group>
        {summary.error ? <ProblemAlert error={summary.error} /> : null}
        <ScrollArea.Autosize mah={360}>
          <Stack gap={2}>
            {(data?.items ?? []).map((a) => {
              const unread = data?.seenAt == null || a.lastRaisedAt > data.seenAt
              return (
                <UnstyledButton key={a.id} onClick={() => open(a.id)} className="keel-alarm-item" data-testid="keel-alarm-item"
                  data-alarm-id={a.id} data-severity={a.severity} data-unread={unread ? 'true' : 'false'} p={6}>
                  <Group gap="xs" wrap="nowrap" align="flex-start">
                    <Box c={severityColor(a.severity)} mt={2}><SeverityIcon severity={a.severity} /></Box>
                    <Stack gap={0} style={{ minWidth: 0, flex: 1 }}>
                      <Text fz="sm" fw={unread ? 600 : 400} truncate>{a.caption} · {scopeLabel(a)}</Text>
                      <Text fz="xs" c="dimmed" lineClamp={2}>{a.message}</Text>
                      <Text fz="xs" c="dimmed">{formatAlarmTime(a.lastRaisedAt, a.timeZone)} · {t(`alarms.state.${a.state}`)}</Text>
                    </Stack>
                  </Group>
                </UnstyledButton>
              )
            })}
            {data && data.items.length === 0 ? <Text fz="sm" c="dimmed" p={6} data-testid="keel-alarm-none">{t('alarms.noneOpen')}</Text> : null}
          </Stack>
        </ScrollArea.Autosize>
        <Group justify="space-between" mt={6}>
          <Button variant="subtle" size="compact-sm" onClick={() => seen.mutate()} disabled={(data?.unread ?? 0) === 0}
            data-testid="keel-alarm-mark-read">
            {t('alarms.markRead')}
          </Button>
          <Anchor component={Link} to={paths.alarms()} fz="sm" onClick={() => setOpened(false)} data-testid="keel-alarm-console-link">
            {t('alarms.openConsole')}
          </Anchor>
        </Group>
      </Popover.Dropdown>
    </Popover>
  )
}
