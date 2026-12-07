import { Alert, Badge, Group, List, ScrollArea, Stack, Text } from '@mantine/core'
import type { BulkResult } from '../../api/bulkTypes'
import type { EntityMeta } from '../../api/types'
import { formatNumber } from '../../format'
import { t } from '../../i18n/i18n'
import { changedCount, problemCount } from './bulkModel'

const n = (value: number) => formatNumber(value, 'int64')

/** Rows listed in the result (the rest is summarized). */
const MAX_LISTED = 50

/** Outcome of a bulk request: what happened overall, counts, and the rows that were not changed with their messages. */
export function BulkResultView({ entity, result }: { entity: EntityMeta; result: BulkResult }) {
  const changed = changedCount(result)
  const problems = problemCount(result)
  const deleted = result.deleted !== undefined
  const color = result.status === 'rolledBack' ? 'red' : problems > 0 || result.forbidden > 0 ? 'yellow' : 'green'
  const headline =
    result.status === 'preview'
      ? t(deleted ? 'bulk.result.previewDelete' : 'bulk.result.preview', { count: n(changed) })
      : result.status === 'rolledBack'
        ? t('bulk.result.rolledBack', { count: n(problems) })
        : t(deleted ? 'bulk.result.deleted' : 'bulk.result.updated', { count: n(changed) })
  const caption = (member: string | undefined) => (member ? (entity.members.find((m) => m.name === member)?.caption ?? member) : null)
  const listed = result.rows.slice(0, MAX_LISTED)
  return (
    <Stack gap="xs" data-testid="keel-bulk-result" data-status={result.status}>
      <Alert color={color} variant="light" title={headline} role="status">
        <Group gap="xs">
          {result.unchanged ? <Badge variant="light" color="gray" tt="none">{t('bulk.result.unchanged', { count: n(result.unchanged) })}</Badge> : null}
          {result.failed ? <Badge variant="light" color="red" tt="none" data-testid="keel-bulk-failed">{t('bulk.result.failed', { count: n(result.failed) })}</Badge> : null}
          {result.stale ? <Badge variant="light" color="orange" tt="none">{t('bulk.result.stale', { count: n(result.stale) })}</Badge> : null}
          {result.forbidden ? <Badge variant="light" color="gray" tt="none" data-testid="keel-bulk-forbidden">{t('bulk.result.forbidden', { count: n(result.forbidden) })}</Badge> : null}
          {result.notFound ? <Badge variant="light" color="gray" tt="none">{t('bulk.result.notFound', { count: n(result.notFound) })}</Badge> : null}
        </Group>
      </Alert>
      {listed.length > 0 ? (
        <ScrollArea.Autosize mah={220} type="auto">
          <List size="sm" spacing={4}>
            {listed.map((row) => (
              <List.Item key={row.id} data-testid="keel-bulk-row" data-row-status={row.status}>
                <Text span fz="xs" c="dimmed" ff="monospace">{row.id.slice(0, 8)}</Text>{' '}
                {row.messages.map((m, i) => (
                  <Text span fz="sm" key={i}>
                    {caption(m.member) ? `${caption(m.member)}: ` : ''}
                    {m.text}{' '}
                  </Text>
                ))}
              </List.Item>
            ))}
          </List>
        </ScrollArea.Autosize>
      ) : null}
      {result.rows.length > MAX_LISTED ? (
        <Text fz="xs" c="dimmed">{t('bulk.result.more', { count: n(result.rows.length - MAX_LISTED) })}</Text>
      ) : null}
    </Stack>
  )
}
