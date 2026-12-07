import { Anchor, Button, Group, Loader, Stack, Text, Timeline, Title } from '@mantine/core'
import { Link } from '@tanstack/react-router'
import { useMeta } from '../api/hooks'
import type { TrendChartMeta } from '../api/trendTypes'
import { formatAlarmTime } from '../calendar/siteTime'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { TrendView } from '../views/trend/TrendView'
import { SeverityBadge, StateBadge, scopeLabel, type CommandDialog } from './AlarmBits'
import { useAlarmCommand, useAlarmDetail, useAlarmsMeta } from './alarmHooks'
import { alarmWindow, type Alarm } from './alarmModel'

/** The trend chart of a telemetry alarm: the rule's member for the scope object, around the alarm (raise − 1 h … clear + 1 h). */
function AlarmTrend({ alarm }: { alarm: Alarm }) {
  const meta = useMeta()
  const rule = useAlarmsMeta()?.rules.find((r) => r.id === alarm.rule)
  const entity = meta.data?.entities.find((e) => e.id === alarm.entity && e.kind === 'telemetry')
  const member = rule?.member
  const scope = rule?.scope
  if (!entity || !member || !scope || !entity.members.some((m) => m.name === member)) return null
  const chart: TrendChartMeta = {
    name: `alarm:${alarm.rule}`, caption: alarm.caption, members: [member], aggregate: 'avg', envelope: true, splitBy: null,
    scope, scopeEntity: alarm.scopeEntity, defaultRange: '24h',
  }
  return (
    <div data-testid="keel-alarm-trend">
      <TrendView entity={entity} charts={[chart]} filter={{ field: scope, op: 'eq', value: alarm.scopeId }} height={220}
        initialWindow={alarmWindow(alarm)} />
    </div>
  )
}

/** One alarm: header, commands, the trend chart (telemetry) and the timeline (raise, acknowledge, shelve, clear, comments). */
export function AlarmDetailPane({ id, onCommand }: { id: string; onCommand: (dialog: CommandDialog) => void }) {
  const detail = useAlarmDetail(id)
  const unshelve = useAlarmCommand()
  const meta = useMeta()
  if (detail.isPending) return <Loader size="sm" aria-label={t('common.loading')} />
  if (detail.error) return <ProblemAlert error={detail.error} />
  const { alarm, events } = detail.data
  const scopeEntity = meta.data?.entities.find((e) => e.id === alarm.scopeEntity)
  const canOpenScope = !!scopeEntity?.operations.read && !!scopeEntity.operations.navigate && alarm.scopeName !== null
  return (
    <Stack gap="sm" data-testid="keel-alarm-detail" data-alarm-id={alarm.id} data-state={alarm.state}>
      <Group gap="xs">
        <SeverityBadge severity={alarm.severity} />
        <StateBadge state={alarm.state} shelved={alarm.shelved} />
      </Group>
      <Title order={4}>{alarm.caption}</Title>
      <Text fz="sm">{alarm.message}</Text>
      <Text fz="sm" c="dimmed">
        {canOpenScope ? (
          <Anchor component={Link} to={paths.detail(alarm.scopeEntity, alarm.scopeId)} data-testid="keel-alarm-scope-link">{scopeLabel(alarm)}</Anchor>
        ) : scopeLabel(alarm)}
        {' · '}{t('alarms.raisedAt', { time: formatAlarmTime(alarm.raisedAt, alarm.timeZone) })}
        {alarm.occurrences > 1 ? ` · ${t('alarms.occurrences', { count: alarm.occurrences })}` : ''}
        {alarm.shelvedUntil ? ` · ${t('alarms.shelvedUntil', { time: formatAlarmTime(alarm.shelvedUntil, alarm.timeZone) })}` : ''}
      </Text>
      {alarm.canHandle ? (
        <Group gap="xs">
          {alarm.state === 'active' || alarm.state === 'cleared' ? (
            <Button size="xs" onClick={() => onCommand({ kind: 'ack', alarm })} data-testid="keel-alarm-ack">{t('alarms.ack')}</Button>
          ) : null}
          {alarm.shelved ? (
            <Button size="xs" variant="default" loading={unshelve.isPending} onClick={() => unshelve.mutate({ kind: 'unshelve', id: alarm.id })}
              data-testid="keel-alarm-unshelve">{t('alarms.unshelve')}</Button>
          ) : (
            <Button size="xs" variant="default" onClick={() => onCommand({ kind: 'shelve', alarm })} data-testid="keel-alarm-shelve">{t('alarms.shelve')}</Button>
          )}
          <Button size="xs" variant="subtle" onClick={() => onCommand({ kind: 'comment', alarm })} data-testid="keel-alarm-add-comment">{t('alarms.addComment')}</Button>
        </Group>
      ) : (
        <Text fz="xs" c="dimmed" data-testid="keel-alarm-readonly">{t('alarms.readOnly')}</Text>
      )}
      {unshelve.error ? <ProblemAlert error={unshelve.error} /> : null}
      <AlarmTrend alarm={alarm} />
      <Title order={5}>{t('alarms.timeline')}</Title>
      <Timeline bulletSize={14} lineWidth={2} active={events.length - 1} data-testid="keel-alarm-timeline">
        {events.map((e) => (
          <Timeline.Item key={e.id} title={t(`alarms.event.${e.kind}`)} data-kind={e.kind}>
            <Text fz="xs" c="dimmed">
              {formatAlarmTime(e.at, alarm.timeZone)}
              {e.user ? ` · ${e.user}` : ` · ${t('alarms.system')}`}
              {e.value !== null ? ` · ${t('alarms.value', { value: e.value })}` : ''}
              {e.shelvedUntil ? ` · ${t('alarms.shelvedUntil', { time: formatAlarmTime(e.shelvedUntil, alarm.timeZone) })}` : ''}
            </Text>
            {e.comment ? <Text fz="sm">{e.comment}</Text> : null}
          </Timeline.Item>
        ))}
      </Timeline>
    </Stack>
  )
}
