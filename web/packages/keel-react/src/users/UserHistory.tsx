import { Box, Loader, Stack, Text, Timeline, Title } from '@mantine/core'
import { IconHistory } from '@tabler/icons-react'
import { formatDateTime } from '../format'
import { t } from '../i18n/i18n'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { useUserHistory } from './hooks'
import { historyValue } from './users'

const changeLabel = (member: string): string =>
  member === 'roles' ? t('users.change.roles') : member === 'active' ? t('users.change.active') : member

/** The audited role and status changes of one user (`/api/users/{id}/history`), newest first. */
export function UserHistory({ id }: { id: string }) {
  const history = useUserHistory(id)
  const labels = { active: t('users.status.active'), inactive: t('users.status.inactive'), none: t('users.noTokenRoles') }
  return (
    <Stack gap="xs" data-testid="keel-user-history">
      <Title order={4}>{t('users.history')}</Title>
      {history.isPending ? <Loader size="sm" aria-label={t('common.loading')} /> : null}
      {history.isError ? <ProblemAlert error={history.error} /> : null}
      {history.data && history.data.items.length === 0 ? <Text c="dimmed" fz="sm">{t('users.historyEmpty')}</Text> : null}
      {history.data && history.data.items.length > 0 ? (
        <Timeline bulletSize={22} lineWidth={2}>
          {history.data.items.map((entry, i) => (
            <Timeline.Item key={`${entry.at}:${i}`} bullet={<IconHistory size={12} aria-hidden />} data-testid="keel-user-history-entry"
              title={
                <Text fz="sm">
                  <Text span c="dimmed">{t('users.historyBy', { name: entry.userName })}</Text>{' · '}
                  <Text span c="dimmed" component="time" dateTime={entry.at}>{formatDateTime(entry.at)}</Text>
                </Text>
              }>
              {entry.reason ? <Text fz="xs" c="dimmed" fs="italic">{entry.reason}</Text> : null}
              <Box component="ul" m={0} pl="md" mt={4}>
                {entry.changes.map((c, j) => (
                  <Text key={j} component="li" fz="sm">
                    <Text span fw={500}>{changeLabel(c.m)}</Text>{': '}
                    <Text span td="line-through" c="dimmed">{historyValue(c.o, labels)}</Text>{' → '}
                    <Text span>{historyValue(c.n, labels)}</Text>
                  </Text>
                ))}
              </Box>
            </Timeline.Item>
          ))}
        </Timeline>
      ) : null}
    </Stack>
  )
}
