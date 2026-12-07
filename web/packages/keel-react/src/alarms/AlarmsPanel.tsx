import { Button, Group, Loader, Stack, Text } from '@mantine/core'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { t } from '../i18n/i18n'
import type { PanelProps } from '../registry/registry'
import { paths } from '../shell/paths'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { AlarmCommandModal, type CommandDialog } from './AlarmBits'
import { AlarmTable, consoleFilter } from './AlarmConsole'
import { useAlarmList, useAlarmsMeta } from './alarmHooks'

/**
 * The Alarms tab of a scope entity's detail view (layout panel `panel:alarms`): the object's alarms, open and past, newest first. The
 * server adds the panel only when the caller can see a rule about the entity; rows open the alarm in the console.
 */
export function AlarmsPanel({ entity, id }: PanelProps) {
  const meta = useAlarmsMeta()
  const navigate = useNavigate()
  const [dialog, setDialog] = useState<CommandDialog>(null)
  const relevant = meta?.rules.some((r) => r.scopeEntity === entity.id) ?? false
  const list = useAlarmList(consoleFilter('all', [], null, true, { entity: entity.id, id }), relevant)
  if (!relevant) return <Text c="dimmed" fz="sm" data-testid="keel-alarms-panel-empty">{t('alarms.empty')}</Text>
  if (list.isPending) return <Loader size="sm" aria-label={t('common.loading')} />
  const items = list.data?.pages.flatMap((p) => p.items) ?? []
  return (
    <Stack gap="xs" data-testid="keel-alarms-panel">
      {list.error ? <ProblemAlert error={list.error} /> : null}
      {items.length === 0 ? (
        <Text c="dimmed" fz="sm" data-testid="keel-alarms-panel-empty">{t('alarms.emptyObject')}</Text>
      ) : (
        <AlarmTable items={items} compact onOpen={(a) => void navigate({ to: paths.alarms({ alarm: a.id }) })} onCommand={setDialog} />
      )}
      {list.hasNextPage ? (
        <Group justify="center">
          <Button variant="default" size="xs" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('alarms.loadMore')}</Button>
        </Group>
      ) : null}
      <AlarmCommandModal dialog={dialog} onClose={() => setDialog(null)} />
    </Stack>
  )
}
