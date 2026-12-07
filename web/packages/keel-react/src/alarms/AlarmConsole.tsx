import { Button, Chip, Drawer, Group, Loader, SegmentedControl, Select, Stack, Switch, Table, Text, Title } from '@mantine/core'
import { ScheduleButton } from '../schedules/ScheduleButton'
import { alarmsDraft } from '../schedules/scheduleModel'
import { IconBellRinging } from '@tabler/icons-react'
import { useNavigate, useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { formatAlarmTime } from '../calendar/siteTime'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { ProblemAlert, ViewProblem } from '../views/common/ProblemAlert'
import { AlarmCommandModal, SeverityBadge, StateBadge, scopeLabel, type CommandDialog } from './AlarmBits'
import { AlarmDetailPane } from './AlarmDetailPane'
import { useAlarmList, useAlarmsMeta } from './alarmHooks'
import type { Alarm, AlarmFilter, AlarmSeverity, AlarmState } from './alarmModel'

const STATE_FILTERS = ['open', 'active', 'acknowledged', 'cleared', 'closed', 'all'] as const
type StateFilter = (typeof STATE_FILTERS)[number]
const SEVERITIES: readonly AlarmSeverity[] = ['critical', 'warning', 'info']

const pickState = (value: unknown): StateFilter =>
  typeof value === 'string' && (STATE_FILTERS as readonly string[]).includes(value) ? (value as StateFilter) : 'open'
const pickSeverities = (value: unknown): AlarmSeverity[] =>
  typeof value === 'string' ? value.split(',').filter((s): s is AlarmSeverity => (SEVERITIES as readonly string[]).includes(s)) : []

/** The alarm filter of the console's controls. */
export const consoleFilter = (state: StateFilter, severities: readonly AlarmSeverity[], rule: string | null, shelved: boolean,
  scope?: { entity: string; id: string }): AlarmFilter => ({
  states: state === 'all' ? undefined : [state as AlarmState | 'open'],
  severities: severities.length > 0 ? [...severities] : undefined,
  rules: rule ? [rule] : undefined,
  scopeEntity: scope?.entity ?? null,
  scope: scope?.id ?? null,
  shelved: shelved ? null : false,
  take: 50,
})

/** The alarm table of the console and the Alarms panel (rows open the detail). */
// Badges keep their full text in narrow tables (a dashboard widget): the message column gives way instead.
const FIT = { width: 'max-content' } as const

export function AlarmTable({ items, onOpen, onCommand, compact = false }: {
  items: readonly Alarm[]
  onOpen: (alarm: Alarm) => void
  onCommand?: (dialog: CommandDialog) => void
  compact?: boolean
}) {
  return (
    <Table highlightOnHover striped verticalSpacing={compact ? 4 : 'xs'} data-testid="keel-alarm-table">
      <Table.Thead>
        <Table.Tr>
          <Table.Th>{t('alarms.col.severity')}</Table.Th>
          <Table.Th>{t('alarms.col.alarm')}</Table.Th>
          {compact ? null : <Table.Th>{t('alarms.col.object')}</Table.Th>}
          <Table.Th>{t('alarms.col.state')}</Table.Th>
          <Table.Th>{t('alarms.col.raised')}</Table.Th>
          {onCommand ? <Table.Th aria-label={t('alarms.col.actions')} /> : null}
        </Table.Tr>
      </Table.Thead>
      <Table.Tbody>
        {items.map((a) => (
          <Table.Tr key={a.id} onClick={() => onOpen(a)} style={{ cursor: 'pointer' }} className="keel-alarm-row" data-testid="keel-alarm-row"
            data-alarm-id={a.id} data-severity={a.severity} data-state={a.state}>
            <Table.Td><div style={FIT}><SeverityBadge severity={a.severity} /></div></Table.Td>
            <Table.Td>
              <Text fz="sm" fw={500}>{a.caption}</Text>
              <Text fz="xs" c="dimmed" lineClamp={1}>{a.message}</Text>
            </Table.Td>
            {compact ? null : <Table.Td><Text fz="sm">{scopeLabel(a)}</Text></Table.Td>}
            <Table.Td><div style={FIT}><StateBadge state={a.state} shelved={a.shelved} /></div></Table.Td>
            <Table.Td><Text fz="sm" component="time" dateTime={a.lastRaisedAt}>{formatAlarmTime(a.lastRaisedAt, a.timeZone)}</Text></Table.Td>
            {onCommand ? (
              <Table.Td onClick={(e) => e.stopPropagation()}>
                {a.canHandle && (a.state === 'active' || a.state === 'cleared') ? (
                  <Button size="compact-xs" variant="light" onClick={() => onCommand({ kind: 'ack', alarm: a })} data-testid="keel-alarm-row-ack">
                    {t('alarms.ack')}
                  </Button>
                ) : null}
              </Table.Td>
            ) : null}
          </Table.Tr>
        ))}
      </Table.Tbody>
    </Table>
  )
}

/**
 * The alarm console (route `/_keel/alarms`): the caller's visible alarms with state, severity, rule and shelved filters (`?state=`,
 * `?severity=` preset them), newest first with "Load more"; a row opens the alarm in a drawer (`?alarm=<id>`: timeline, trend chart,
 * acknowledge / shelve / comment when allowed). Lists refresh live through the change stream.
 */
export function AlarmConsole() {
  const meta = useAlarmsMeta()
  const search = useSearch({ strict: false }) as Record<string, unknown>
  const navigate = useNavigate()
  const [state, setState] = useState<StateFilter>(() => pickState(search.state))
  const [severities, setSeverities] = useState<AlarmSeverity[]>(() => pickSeverities(search.severity))
  const [rule, setRule] = useState<string | null>(null)
  const [shelved, setShelved] = useState(true)
  const [dialog, setDialog] = useState<CommandDialog>(null)
  const list = useAlarmList(consoleFilter(state, severities, rule, shelved), meta !== undefined)
  const selected = typeof search.alarm === 'string' && search.alarm.length > 0 ? search.alarm : null
  const select = (id: string | null) => void navigate({ to: paths.alarms(id ? { alarm: id } : undefined), replace: true })
  if (!meta) {
    return (
      <Stack gap="md" data-testid="keel-alarm-console" data-empty="true">
        <Title order={3}>{t('alarms.title')}</Title>
        <Text c="dimmed" data-testid="keel-alarm-unavailable">{t('alarms.unavailable')}</Text>
      </Stack>
    )
  }
  if (list.isPending) return <Loader size="sm" m="xl" aria-label={t('common.loading')} />
  if (list.isError && !list.data) return <ViewProblem error={list.error} />
  const items = list.data?.pages.flatMap((p) => p.items) ?? []
  return (
    <Stack gap="md" data-testid="keel-alarm-console" maw={1400}>
      <Group gap="xs">
        <IconBellRinging size={22} aria-hidden />
        <Title order={3}>{t('alarms.title')}</Title>
        <ScheduleButton kind="subscription" label={t('schedules.notifyAlarms')} draft={() => alarmsDraft('critical')} testId="keel-alarm-notify" />
        <ScheduleButton label={t('schedules.alarmDigest')} draft={() => alarmsDraft('warning', 'report')} testId="keel-alarm-digest" />
      </Group>
      {list.isError ? <ProblemAlert error={list.error} /> : null}
      <Group gap="sm" align="flex-end" wrap="wrap">
        <SegmentedControl aria-label={t('alarms.filter.state')} value={state} onChange={(v) => setState(pickState(v))} data-testid="keel-alarm-filter-state"
          data={STATE_FILTERS.map((s) => ({ value: s, label: t(`alarms.filter.${s}`) }))} />
        <Chip.Group multiple value={severities} onChange={(v) => setSeverities(pickSeverities(v.join(',')))}>
          <Group gap={4} data-testid="keel-alarm-filter-severity" role="group" aria-label={t('alarms.filter.severity')}>
            {SEVERITIES.map((s) => <Chip key={s} value={s} size="xs" variant="light">{t(`alarms.severity.${s}`)}</Chip>)}
          </Group>
        </Chip.Group>
        <Select placeholder={t('alarms.filter.allRules')} aria-label={t('alarms.filter.rule')} clearable value={rule} onChange={setRule} size="xs" w={220}
          data={meta.rules.map((r) => ({ value: r.id, label: r.caption }))} data-testid="keel-alarm-filter-rule" />
        <Switch label={t('alarms.filter.shelved')} checked={shelved} onChange={(e) => setShelved(e.currentTarget.checked)} size="sm"
          data-testid="keel-alarm-filter-shelved" />
      </Group>
      <AlarmTable items={items} onOpen={(a) => select(a.id)} onCommand={setDialog} />
      {items.length === 0 ? <Text c="dimmed" fz="sm" data-testid="keel-alarm-empty">{t('alarms.empty')}</Text> : null}
      {list.hasNextPage ? (
        <Group justify="center">
          <Button variant="default" size="xs" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('alarms.loadMore')}</Button>
        </Group>
      ) : null}
      <Drawer opened={selected !== null} onClose={() => select(null)} position="right" size="lg" title={t('alarms.detailTitle')}>
        {selected ? <AlarmDetailPane id={selected} onCommand={setDialog} /> : null}
      </Drawer>
      <AlarmCommandModal dialog={dialog} onClose={() => setDialog(null)} />
    </Stack>
  )
}
