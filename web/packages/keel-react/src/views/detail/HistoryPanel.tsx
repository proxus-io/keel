import { Badge, Box, Button, Group, Loader, Stack, Text, Timeline } from '@mantine/core'
import { IconEdit, IconLink, IconPlayerPlay, IconPlus, IconTrash, IconUnlink } from '@tabler/icons-react'
import { useHistory, useMeta } from '../../api/hooks'
import type { HistoryEntry } from '../../api/types'
import { formatDateTime } from '../../format'
import type { PanelProps } from '../../registry/registry'
import { ProblemAlert } from '../common/ProblemAlert'
import { actionCaption, historyLines, mergePages, opLabel, partCaption } from './history'
import { t } from '../../i18n/i18n'
import { UserName } from '../../users/UserName'

const icons: Record<HistoryEntry['op'], typeof IconEdit> = {
  create: IconPlus,
  update: IconEdit,
  delete: IconTrash,
  link: IconLink,
  unlink: IconUnlink,
  action: IconPlayerPlay,
}

/**
 * The History tab of an audited entity's detail view (layout panel `panel:history`): who changed what and when, newest first,
 * with the server-trimmed changes (members the caller cannot read are absent, sensitive values hidden). Loads 50 entries at a time.
 */
export function HistoryPanel({ entity, id }: PanelProps) {
  const meta = useMeta()
  const history = useHistory(entity.id, id)
  if (history.isPending) return <Loader size="sm" aria-label={t('history.loading')} />
  if (history.isError) return <ProblemAlert error={history.error} onRetry={() => void history.refetch()} />
  const { entries, references } = mergePages(history.data.pages)
  if (entries.length === 0) return <Text c="dimmed" size="sm" data-testid="keel-history-empty">{t('history.none')}</Text>
  return (
    <Stack gap="sm" data-testid="keel-history">
      <Timeline bulletSize={24} lineWidth={2} aria-label={t('history.of', { entity: entity.caption })}>
        {entries.map((entry) => {
          const Icon = icons[entry.op]
          const part = partCaption(entry, entity, meta.data)
          const lines = historyLines(entry, entity, meta.data, references)
          return (
            <Timeline.Item key={entry.id} bullet={<Icon size={14} aria-hidden />} data-testid="keel-history-entry" data-op={entry.op}
              title={
                <Group gap={6} wrap="wrap">
                  <Text fw={600} size="sm" component="span">{opLabel[entry.op]}{part ? ` ${part}` : ''}{entry.action ? `: ${actionCaption(entry.action, entity)}` : ''}</Text>
                  <Text size="sm" c="dimmed" component="span">{t('history.by', { user: entry.user.name })}</Text>
                  <Text size="sm" c="dimmed" component="time" dateTime={entry.at}>{formatDateTime(entry.at)}</Text>
                </Group>
              }>
              {entry.reason ? <Text size="xs" c="dimmed" fs="italic" data-testid="keel-history-reason">{t('history.reason', { reason: entry.reason })}</Text> : null}
              {lines.length > 0 ? (
                <Box component="ul" m={0} pl="md" mt={4}>
                  {lines.map((line) => (
                    <Text key={line.key} component="li" size="sm" data-testid="keel-history-change" data-member={line.label}>
                      <Text span fw={500}>{line.label}</Text>
                      {': '}
                      {line.masked ? (
                        <Badge size="xs" variant="light" color="gray" data-testid="keel-history-masked">{t('history.valueHidden')}</Badge>
                      ) : line.targets ? (
                        line.targets.length > 0 ? line.targets.join(', ') : <Text span c="dimmed">{t('history.notVisible')}</Text>
                      ) : (
                        <>
                          {line.old !== undefined ? <Text span td="line-through" c="dimmed">{line.userIds?.old ? <UserName id={line.userIds.old} /> : line.old}</Text> : null}
                          {line.old !== undefined && line.new !== undefined ? ' → ' : null}
                          {line.new !== undefined ? <Text span>{line.userIds?.new ? <UserName id={line.userIds.new} /> : line.new}</Text> : null}
                        </>
                      )}
                    </Text>
                  ))}
                </Box>
              ) : null}
            </Timeline.Item>
          )
        })}
      </Timeline>
      {history.hasNextPage ? (
        <Button variant="subtle" size="xs" onClick={() => void history.fetchNextPage()} loading={history.isFetchingNextPage}
          data-testid="keel-history-more" style={{ alignSelf: 'flex-start' }}>
          {t('history.older')}
        </Button>
      ) : null}
    </Stack>
  )
}
