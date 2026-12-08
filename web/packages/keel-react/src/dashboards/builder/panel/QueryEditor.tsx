import { ActionIcon, Badge, Group, NumberInput, Paper, Select, Stack, Switch, Tooltip } from '@mantine/core'
import { IconEye, IconEyeOff, IconTrash } from '@tabler/icons-react'
import { useMeta } from '../../../api/hooks'
import type { EntityMeta, MetaDocument } from '../../../api/types'
import { t } from '../../../i18n/i18n'
import { findEntity } from '../../../model'
import type { AlarmQuery, EntityQuery, ExpressionQuery, LatestQuery, ObjectSeriesQuery, TelemetryQuery, WidgetQuery } from '../../model/doc'
import type { QueryResult } from '../../model/wire'
import { FilterField } from '../FilterField'
import type { PickerSource } from '../model/catalog'
import { defaultQuery, groupMembers, numericMembers, readable, seriesEntities, telemetryEntities } from '../model/queryFactory'
import { EntitySelect, MemberSelect, MembersMultiSelect, pickableMembers } from '../pickers'
import { ExpressionQueryEditor } from './ExpressionQueryEditor'
import { AggregatesList, BucketSelect, LiveField, ObjectRef, SeriesList } from './queryParts'

type ServerSource = Exclude<WidgetQuery['source'], 'expression'>

// Expression queries are added by their own action (QueryTab), never by switching the source of a query.
const SOURCES: ServerSource[] = ['entity', 'telemetry', 'latest', 'objectSeries', 'alarms']
const pickerOf = (s: ServerSource): PickerSource => (s === 'latest' ? 'objectSeries' : s)

export interface QueryEditorProps {
  query: WidgetQuery
  widgetType: string
  onChange: (q: WidgetQuery) => void
  onRemove: () => void
  /** Variable names (filters, object references). */
  variables: readonly string[]
  /** Every query of the widget (expression queries: refs and their summaries). */
  queries?: readonly WidgetQuery[]
  /** Raw preview results of the server queries (expression queries: field completion). */
  results?: readonly QueryResult[]
  /** Hides queries (expression queries: "show only the result"). */
  onHideRefs?: (refs: string[]) => void
}

/** One query (A, B, ...) of a widget: source, entity / signals, aggregation, grouping, filter with variables, live streaming. */
export function QueryEditor(props: QueryEditorProps) {
  const { query, queries, results, onChange, onRemove, onHideRefs } = props
  if (query.source === 'expression') {
    return <ExpressionQueryEditor query={query} queries={queries ?? [query]} results={results} onChange={onChange} onRemove={onRemove} onHideRefs={onHideRefs ?? (() => {})} />
  }
  return <ServerQueryEditor {...props} query={query} />
}

function ServerQueryEditor({ query, widgetType, onChange, onRemove, variables }: QueryEditorProps & { query: Exclude<WidgetQuery, ExpressionQuery> }) {
  const meta = useMeta().data
  const switchSource = (source: ServerSource) => {
    const current = 'entity' in query ? findEntity(meta, query.entity ?? '') : undefined
    const candidates = source === 'telemetry' ? telemetryEntities(meta) : source === 'latest' || source === 'objectSeries' ? seriesEntities(meta) : readable(meta)
    const entity = candidates.find((e) => e.id === current?.id) ?? candidates[0]
    const type = source === 'objectSeries' ? 'timeseries' : source === 'latest' ? 'stat' : widgetType
    const next = defaultQuery(pickerOf(source), type, entity, { objectParam: variables[0] })
    if (next) onChange({ ...next, ref: query.ref })
  }
  return (
    <Paper withBorder radius="sm" p="xs" data-testid="keel-dashbuild-query" data-ref={query.ref}>
      <Stack gap="xs">
        <Group justify="space-between" wrap="nowrap">
          <Group gap={6} wrap="nowrap">
            <Badge variant="filled" radius="sm" size="lg">{query.ref}</Badge>
            <Select size="xs" w={170} value={query.source} aria-label={t('dashbuild.query.source')} allowDeselect={false}
              data={SOURCES.map((s) => ({ value: s, label: t(`dashbuild.query.source.${s}`) }))} onChange={(s) => s && s !== query.source && switchSource(s as ServerSource)}
              data-testid="keel-dashbuild-query-source" />
          </Group>
          <Group gap={2} wrap="nowrap">
            <Tooltip label={query.hidden ? t('dashbuild.query.show') : t('dashbuild.query.hide')}>
              <ActionIcon variant="subtle" onClick={() => onChange({ ...query, hidden: query.hidden ? undefined : true })} aria-label={t('dashbuild.query.hide')}
                aria-pressed={!!query.hidden} data-testid="keel-dashbuild-query-hide">
                {query.hidden ? <IconEyeOff size={14} /> : <IconEye size={14} />}
              </ActionIcon>
            </Tooltip>
            <ActionIcon variant="subtle" color="red" onClick={onRemove} aria-label={t('dashbuild.remove')}><IconTrash size={14} /></ActionIcon>
          </Group>
        </Group>
        {query.source === 'entity' ? <EntityForm q={query} meta={meta} onChange={onChange} variables={variables} /> : null}
        {query.source === 'telemetry' ? <TelemetryForm q={query} meta={meta} onChange={onChange} variables={variables} /> : null}
        {query.source === 'latest' ? <LatestForm q={query} meta={meta} onChange={onChange} variables={variables} /> : null}
        {query.source === 'objectSeries' ? <ObjectSeriesForm q={query} meta={meta} onChange={onChange} variables={variables} /> : null}
        {query.source === 'alarms' ? <AlarmForm q={query} meta={meta} onChange={onChange} variables={variables} /> : null}
      </Stack>
    </Paper>
  )
}

interface FormProps<Q> {
  q: Q
  meta: MetaDocument | undefined
  onChange: (q: WidgetQuery) => void
  variables: readonly string[]
}

const items = (members: { name: string; caption: string }[]) => members.map((m) => ({ value: m.name, label: m.caption }))
const dateMembers = (e: EntityMeta | undefined) => pickableMembers(e, (m) => m.dataType === 'dateTime' || m.dataType === 'date')

function EntityForm({ q, meta, onChange, variables }: FormProps<EntityQuery>) {
  const entity = findEntity(meta, q.entity)
  const grouped = !!q.groupBy || !!q.aggregates?.length
  return (
    <Stack gap="xs">
      <EntitySelect entities={readable(meta)} value={q.entity} onChange={(id) => id && onChange({ ref: q.ref, source: 'entity', entity: id, aggregates: [{ fn: 'count' }] })} />
      {entity ? (
        <>
          <Group grow gap="xs">
            <MemberSelect members={dateMembers(entity)} value={q.timeField} clearable label={t('dashbuild.query.timeField')} onChange={(timeField) => onChange({ ...q, timeField })} />
            <MemberSelect members={groupMembers(entity)} value={q.groupBy} clearable label={t('dashbuild.query.groupBy')}
              onChange={(groupBy) => onChange({ ...q, groupBy, aggregates: groupBy && !q.aggregates?.length ? [{ fn: 'count' }] : q.aggregates })} />
          </Group>
          <AggregatesList value={q.aggregates ?? []} fields={items(numericMembers(entity))}
            onChange={(aggregates) => onChange({ ...q, aggregates: aggregates.length ? aggregates : undefined })} />
          {!grouped ? (
            <MembersMultiSelect members={pickableMembers(entity)} value={q.select ?? []} label={t('dashbuild.query.columns')}
              onChange={(select) => onChange({ ...q, select: select.length ? select : undefined })} />
          ) : null}
          <Group grow gap="xs" align="flex-end">
            <NumberInput size="xs" label={t('dashbuild.query.take')} min={1} max={10000} value={q.take ?? ''} onChange={(v) => onChange({ ...q, take: typeof v === 'number' ? v : undefined })} />
            <Switch size="xs" label={t('dashbuild.query.compare')} checked={!!q.compare} onChange={(e) => onChange({ ...q, compare: e.currentTarget.checked || undefined })} mb={6} />
          </Group>
          <FilterField entity={entity} value={q.filter} variables={variables} onChange={(filter) => onChange({ ...q, filter })} />
        </>
      ) : null}
    </Stack>
  )
}

function TelemetryForm({ q, meta, onChange, variables }: FormProps<TelemetryQuery>) {
  const entity = findEntity(meta, q.entity)
  return (
    <Stack gap="xs">
      <EntitySelect entities={telemetryEntities(meta)} value={q.entity} onChange={(id) => {
        const e = findEntity(meta, id ?? '')
        const next = defaultQuery('telemetry', 'timeseries', e)
        if (next) onChange({ ...next, ref: q.ref })
      }} />
      {entity ? (
        <>
          <SeriesList value={q.series} fields={items(numericMembers(entity))} onChange={(series) => onChange({ ...q, series })} />
          <Group grow gap="xs">
            <MemberSelect members={groupMembers(entity)} value={q.splitBy} clearable label={t('dashbuild.query.splitBy')} onChange={(splitBy) => onChange({ ...q, splitBy })} />
            <NumberInput size="xs" label={t('dashbuild.query.top')} min={1} max={100} value={q.top ?? ''} disabled={!q.splitBy}
              onChange={(v) => onChange({ ...q, top: typeof v === 'number' ? v : undefined })} />
          </Group>
          <BucketSelect value={q.bucket} onChange={(bucket) => onChange({ ...q, bucket })} />
          <FilterField entity={entity} value={q.filter} variables={variables} onChange={(filter) => onChange({ ...q, filter })} />
          <LiveField value={q.live} onChange={(live) => onChange({ ...q, live })} />
        </>
      ) : null}
    </Stack>
  )
}

const seriesItems = (e: EntityMeta | undefined) => (e?.series ?? []).map((s) => ({ value: s.name, label: s.caption }))
const WITHIN = ['15m', '1h', '24h', '7d', '30d'] as const

function LatestForm({ q, meta, onChange, variables }: FormProps<LatestQuery>) {
  const entity = findEntity(meta, q.entity)
  return (
    <Stack gap="xs">
      <EntitySelect entities={seriesEntities(meta)} value={q.entity} onChange={(id) => id && onChange({ ...q, entity: id, series: undefined, ids: { param: variables[0] ?? 'this' } })} />
      {entity ? (
        <>
          <ObjectRef entityId={entity.id} value={q.ids} multiple variables={variables} label={t('dashbuild.query.objects')}
            onChange={(ids) => onChange({ ...q, ids: typeof ids === 'string' ? [ids] : ids })} />
          <Select size="xs" label={t('dashbuild.query.series')} data={seriesItems(entity)} value={q.series?.[0] ?? null} clearable
            placeholder={t('dashbuild.query.allSeries')} onChange={(s) => onChange({ ...q, series: s ? [s] : undefined })} />
          <Select size="xs" label={t('dashbuild.query.within')} value={q.within ?? '24h'} data={WITHIN.map((w) => ({ value: w, label: t(`dashbuild.within.${w}`) }))}
            onChange={(w) => onChange({ ...q, within: (w ?? undefined) as LatestQuery['within'] })} />
          <LiveField value={q.live} windowMode={false} onChange={(live) => onChange({ ...q, live: live ? { mode: 'last', maxHz: live.maxHz } : undefined })} />
        </>
      ) : null}
    </Stack>
  )
}

function ObjectSeriesForm({ q, meta, onChange, variables }: FormProps<ObjectSeriesQuery>) {
  const entity = findEntity(meta, q.entity)
  return (
    <Stack gap="xs">
      <EntitySelect entities={seriesEntities(meta)} value={q.entity} onChange={(id) => {
        const e = findEntity(meta, id ?? '')
        const next = defaultQuery('objectSeries', 'timeseries', e, { objectParam: variables[0] })
        if (next) onChange({ ...next, ref: q.ref })
      }} />
      {entity ? (
        <>
          <ObjectRef entityId={entity.id} value={q.id} variables={variables} label={t('dashbuild.query.object')}
            onChange={(id) => onChange({ ...q, id: Array.isArray(id) ? (id[0] ?? '') : id })} />
          <SeriesList value={q.series} fields={seriesItems(entity)} onChange={(series) => onChange({ ...q, series })} />
          <BucketSelect value={q.bucket} onChange={(bucket) => onChange({ ...q, bucket })} />
          <LiveField value={q.live} onChange={(live) => onChange({ ...q, live })} />
        </>
      ) : null}
    </Stack>
  )
}

const SEVERITIES = ['info', 'warning', 'critical'] as const

function AlarmForm({ q, meta, onChange, variables }: FormProps<AlarmQuery>) {
  return (
    <Stack gap="xs">
      <Group grow gap="xs">
        <Select size="xs" label={t('dashbuild.query.alarmState')} value={q.state ?? 'active'} allowDeselect={false}
          data={(['active', 'unacknowledged', 'all'] as const).map((s) => ({ value: s, label: t(`dashbuild.alarmState.${s}`) }))}
          onChange={(s) => onChange({ ...q, state: (s ?? 'active') as AlarmQuery['state'] })} />
        <Select size="xs" label={t('dashbuild.query.minSeverity')} value={q.minSeverity ?? null} clearable
          data={SEVERITIES.map((s) => ({ value: s, label: t(`dashbuild.severity.${s}`) }))} onChange={(s) => onChange({ ...q, minSeverity: (s ?? undefined) as AlarmQuery['minSeverity'] })} />
      </Group>
      <EntitySelect entities={readable(meta)} value={q.entity} clearable label={t('dashbuild.query.alarmScope')}
        onChange={(entity) => onChange({ ...q, entity, ids: entity ? q.ids : undefined })} />
      {q.entity ? (
        <ObjectRef entityId={q.entity} value={q.ids ?? []} multiple variables={variables} label={t('dashbuild.query.objects')}
          onChange={(ids) => onChange({ ...q, ids: typeof ids === 'string' ? [ids] : ids })} />
      ) : null}
      <NumberInput size="xs" label={t('dashbuild.query.take')} min={1} max={500} value={q.take ?? 50} onChange={(v) => onChange({ ...q, take: typeof v === 'number' ? v : undefined })} />
    </Stack>
  )
}
