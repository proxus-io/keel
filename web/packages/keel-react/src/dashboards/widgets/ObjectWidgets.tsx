// Object widgets that reuse framework views: a Keel list view of an entity (its columns, row → detail) and the alarm table
// (severity / state filters, acknowledge through the normal permission-checked commands).

import { Group, Loader, ScrollArea, Text } from '@mantine/core'
import { useState } from 'react'
import type { Criteria } from '../../api/criteriaTypes'
import { useEntityMeta } from '../../api/hooks'
import { AlarmCommandModal, type CommandDialog } from '../../alarms/AlarmBits'
import { AlarmTable } from '../../alarms/AlarmConsole'
import { useAlarmList, useAlarmsMeta } from '../../alarms/alarmHooks'
import type { AlarmFilter, AlarmSeverity, AlarmState } from '../../alarms/alarmModel'
import { t } from '../../i18n/i18n'
import { paths } from '../../shell/paths'
import { ListWidget as CodeListWidget } from '../../views/dashboard/DashboardWidgets'
import { substituteParams } from '../data/live'
import { useDashboardRuntime } from '../data/runtime'
import { localText } from '../format/fieldConfig'
import type { AlarmQuery, EntityQuery } from '../model/doc'
import type { WidgetRenderProps } from '../registry'
import { useDashNavigate } from './links'
import { optionsOf } from './widgetOptions'
import { WidgetEmpty, WidgetError, WidgetForbidden, WidgetSkeleton } from './WidgetState'

/** A Keel list view (options.entity / view / take; the first entity query's filter and sort narrow it). */
export function ListWidgetView({ widget, id }: WidgetRenderProps) {
  const o = optionsOf('list', widget)
  const runtime = useDashboardRuntime()
  const query = (widget.queries ?? []).find((q): q is EntityQuery => q.source === 'entity')
  const entityId = o.entity || query?.entity || ''
  const { entity, isLoading } = useEntityMeta(entityId)
  if (!entityId) return <WidgetEmpty text={t('dashview.list.noEntity')} />
  if (isLoading) return <WidgetSkeleton shape="table" />
  if (!entity) return <WidgetForbidden />
  const sort = query?.sort?.[0]
  return (
    <ScrollArea h="100%" type="auto" data-testid="keel-dash-list">
      <CodeListWidget entity={entity} widget={{
        id, kind: 'list', caption: localText(widget.title), span: 12, entity: entity.id, take: Math.max(1, Math.min(100, o.take)),
        ...(o.view ? { view: o.view } : {}),
        ...(sort ? { sort: { field: sort.field, desc: !!sort.desc } } : {}),
        ...(query?.filter ? { filter: substituteParams(query.filter, runtime.variables) as Criteria } : {}),
      }} />
    </ScrollArea>
  )
}

const severitiesFrom = (min: AlarmQuery['minSeverity']): AlarmSeverity[] | undefined =>
  !min || min === 'info' ? undefined : min === 'warning' ? ['warning', 'critical'] : ['critical']

const statesFrom = (state: AlarmQuery['state']): AlarmFilter['states'] =>
  state === 'all' ? undefined : state === 'unacknowledged' ? (['active', 'cleared'] satisfies AlarmState[]) : ['open']

/** The alarm filter of an alarm query (object ids from a variable when given as {"param"}). */
export const alarmFilterOf = (query: AlarmQuery | undefined, variables: Record<string, string[]>): AlarmFilter => {
  const ids = !query?.ids ? [] : Array.isArray(query.ids) ? query.ids : (variables[query.ids.param] ?? [])
  return {
    states: statesFrom(query?.state ?? 'active'),
    severities: severitiesFrom(query?.minSeverity),
    scopeEntity: query?.entity ?? null,
    scope: ids.length === 1 ? ids[0]! : null,
    shelved: false,
    take: Math.max(1, Math.min(200, query?.take ?? 50)),
  }
}

export function AlarmsWidgetView({ widget, editing }: WidgetRenderProps) {
  const o = optionsOf('alarms', widget)
  const runtime = useDashboardRuntime()
  const meta = useAlarmsMeta()
  const navigate = useDashNavigate()
  const [dialog, setDialog] = useState<CommandDialog>(null)
  const query = (widget.queries ?? []).find((q): q is AlarmQuery => q.source === 'alarms')
  // `this` (a context dashboard's object) is not a variable of the document: it comes from the runtime's context.
  const variables = runtime.context ? { ...runtime.variables, this: [runtime.context.id] } : runtime.variables
  const list = useAlarmList(alarmFilterOf(query, variables), !!meta)
  if (!meta) return <WidgetEmpty text={t('alarms.empty')} />
  if (list.isPending) return <WidgetSkeleton shape="table" />
  if (list.error && !list.data) return <WidgetError message={list.error instanceof Error ? list.error.message : undefined} />
  const items = list.data?.pages.flatMap((p) => p.items) ?? []
  if (items.length === 0) return <WidgetEmpty text={t('dashview.alarms.none')} />
  return (
    <ScrollArea h="100%" type="auto" data-testid="keel-dash-alarms">
      <AlarmTable items={items} compact={o.compact}
        onOpen={(a) => (editing ? undefined : navigate({ kind: 'route', to: paths.alarms({ alarm: a.id }) }))}
        onCommand={editing ? undefined : setDialog} />
      {list.hasNextPage ? (
        <Group justify="center" p={4}>
          {list.isFetchingNextPage ? <Loader size="xs" /> : (
            <Text component="button" type="button" fz="xs" c="dimmed" className="keel-dash-more" onClick={() => void list.fetchNextPage()}>{t('alarms.loadMore')}</Text>
          )}
        </Group>
      ) : null}
      <AlarmCommandModal dialog={dialog} onClose={() => setDialog(null)} />
    </ScrollArea>
  )
}
