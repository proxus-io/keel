// Default queries and widgets built from metadata: what the data-first picker and the templates put on a new widget. Every choice is
// only a starting point the panel editor can change; members the caller cannot read are never picked.

import type { EntityMeta, MemberMeta, MetaDocument } from '../../../api/types'
import { isNumeric } from '../../../model'
import { t } from '../../../i18n/i18n'
import { localText } from '../../format/fieldConfig'
import type { DashboardDoc, DashboardWidget, ObjectVariable, WidgetQuery } from '../../model/doc'
import type { CatalogEntry, PickerSource } from './catalog'

type SeriesFn = 'avg' | 'min' | 'max' | 'sum' | 'count' | 'last'

const visible = (m: MemberMeta) => m.canRead && !m.hidden && !m.sensitive

export const numericMembers = (entity: EntityMeta): MemberMeta[] =>
  entity.members.filter((m) => visible(m) && isNumeric(m.dataType) && !m.isKey && m.name !== entity.key).sort((a, b) => a.order - b.order)

/** Members to group / split by: enums, booleans, references and short strings (groupable ones first). */
export const groupMembers = (entity: EntityMeta): MemberMeta[] =>
  entity.members
    .filter((m) => visible(m) && !m.isKey && m.groupable && (m.dataType === 'enum' || m.dataType === 'boolean' || m.dataType === 'string' || !!m.reference))
    .sort((a, b) => Number(!!b.enumValues || !!b.reference) - Number(!!a.enumValues || !!a.reference) || a.order - b.order)

/** The field to group by a member: a reference groups by its display path ("Customer.Name"), so categories read as names, not ids. */
export const groupPath = (m: MemberMeta): string => (m.reference && m.lookupPath ? m.lookupPath : m.name)

/** The member restricting rows to the dashboard time (telemetry: its time member; else the first date-time). */
export const timeMember = (entity: EntityMeta): string | undefined =>
  entity.time ?? entity.members.find((m) => visible(m) && (m.dataType === 'dateTime' || m.dataType === 'date'))?.name

export const readable = (meta: MetaDocument | undefined): EntityMeta[] => (meta?.entities ?? []).filter((e) => e.operations.read)

/** Business entities (PostgreSQL) the caller can read. */
export const objectEntities = (meta: MetaDocument | undefined): EntityMeta[] => readable(meta).filter((e) => e.kind === 'entity')

/** Telemetry entities with at least one readable numeric signal. */
export const telemetryEntities = (meta: MetaDocument | undefined): EntityMeta[] =>
  readable(meta).filter((e) => e.kind === 'telemetry' && numericMembers(e).length > 0)

/** Entities with [TimeSeries] series the caller may read (machine signals per object). */
export const seriesEntities = (meta: MetaDocument | undefined): EntityMeta[] => readable(meta).filter((e) => (e.series?.length ?? 0) > 0)

export const hasAlarms = (meta: MetaDocument | undefined): boolean => !!meta?.alarms

/** Entities offered for a picker source. */
export const entitiesFor = (meta: MetaDocument | undefined, source: PickerSource): EntityMeta[] =>
  source === 'entity' ? objectEntities(meta) : source === 'telemetry' ? telemetryEntities(meta) : source === 'objectSeries' ? seriesEntities(meta) : []

const seriesFn = (aggregate: string | undefined, fallback: SeriesFn): SeriesFn =>
  (['avg', 'min', 'max', 'sum', 'count', 'last'] as const).find((f) => f === aggregate) ?? fallback

/** The variable naming the object of an object-series widget: `this` on a context dashboard of that entity, else an object variable
 * of the entity (added when missing, default = first object). */
export const ensureObjectVariable = (doc: DashboardDoc, entity: EntityMeta): { doc: DashboardDoc; name: string } => {
  if (doc.context?.entity === entity.id) return { doc, name: 'this' }
  const existing = doc.variables?.find((v): v is ObjectVariable => v.kind === 'object' && v.entity === entity.id)
  if (existing) return { doc, name: existing.name }
  const taken = new Set((doc.variables ?? []).map((v) => v.name))
  const base = (entity.name.replace(/[^A-Za-z0-9]/g, '') || 'object').replace(/^[^A-Za-z]+/, '') || 'object'
  let name = base.charAt(0).toLowerCase() + base.slice(1)
  for (let n = 2; taken.has(name) || name === 'this'; n++) name = `${base.charAt(0).toLowerCase()}${base.slice(1)}${n}`
  const variable: ObjectVariable = { kind: 'object', name, label: entity.caption, entity: entity.id, default: 'first' }
  return { doc: { ...doc, variables: [...(doc.variables ?? []), variable] }, name }
}

export interface QueryContext {
  /** Variable holding the object of objectSeries / latest queries. */
  objectParam?: string
}

/** A first query of `type` over `entity` from `source` (undefined: the kind needs no query, or nothing fits). */
export const defaultQuery = (source: PickerSource, type: string, entity: EntityMeta | undefined, ctx: QueryContext = {}): WidgetQuery | undefined => {
  if (source === 'alarms') return { ref: 'A', source: 'alarms', state: 'active', take: 50, ...(entity ? { entity: entity.id } : {}) }
  if (source === 'static' || !entity) return undefined
  if (source === 'entity') {
    const timeField = timeMember(entity)
    const first = groupMembers(entity)[0]
    const group = first ? groupPath(first) : undefined
    const base = { ref: 'A', source: 'entity' as const, entity: entity.id, ...(timeField ? { timeField } : {}) }
    if (type === 'table' || type === 'list') {
      const select = entity.listView.columns.filter((c) => !c.includes('.')).slice(0, 6)
      return { ...base, ...(select.length ? { select } : {}), take: 50 }
    }
    if ((type === 'bar' || type === 'pie' || type === 'bargauge') && group) {
      return { ...base, groupBy: group, aggregates: [{ fn: 'count' }], take: 10 }
    }
    return { ...base, aggregates: [{ fn: 'count' }], ...(type === 'stat' && timeField ? { compare: true } : {}) }
  }
  if (source === 'telemetry') {
    const field = numericMembers(entity)[0]?.name
    if (!field) return undefined
    const split = groupMembers(entity)[0]?.name
    const single = type === 'stat' || type === 'gauge'
    const fn: SeriesFn = type === 'gauge' || type === 'bargauge' ? 'last' : 'avg'
    return {
      ref: 'A',
      source: 'telemetry',
      entity: entity.id,
      series: [{ field, fn }],
      bucket: 'auto',
      ...(!single && split && type !== 'timeseries' ? { splitBy: split, top: 10 } : {}),
    }
  }
  const series = entity.series?.[0]
  const param = ctx.objectParam ?? 'this'
  if (!series) return undefined
  if (type === 'timeseries' || type === 'statetimeline') {
    return { ref: 'A', source: 'objectSeries', entity: entity.id, id: { param }, series: [{ field: series.name, fn: seriesFn(series.aggregate, 'avg') }], bucket: 'auto' }
  }
  return { ref: 'A', source: 'latest', entity: entity.id, ids: { param }, series: [series.name], within: '24h' }
}

/** A title naming the data of `query`: "Machine count", "Order by Status", "Machine · Temperature", or the entity. */
export const autoTitle = (query: WidgetQuery, entity: EntityMeta | undefined): string | undefined => {
  if (query.source === 'alarms') return entity ? `${t('dashview.widget.alarms')} · ${entity.caption}` : t('dashview.widget.alarms')
  if (!entity) return undefined
  const memberCaption = (name: string | undefined) => (name ? (entity.members.find((m) => m.name === name || (!!m.reference && m.lookupPath === name))?.caption ??
    entity.series?.find((s) => s.name === name)?.caption ?? name) : undefined)
  if (query.source === 'entity') {
    if (query.groupBy) return t('dashbuild.title.by', { entity: entity.caption, member: memberCaption(query.groupBy) ?? query.groupBy })
    const counting = query.aggregates?.length === 1 && query.aggregates[0]?.fn === 'count'
    return counting ? t('dashbuild.title.count', { entity: entity.caption }) : entity.caption
  }
  const detail =
    query.source === 'telemetry' || query.source === 'objectSeries' ? memberCaption(query.series[0]?.field)
      : query.source === 'latest' ? memberCaption(Array.isArray(query.series) ? query.series[0] : undefined) : undefined
  return detail ? `${entity.caption} · ${detail}` : entity.caption
}

/** A new widget of `entry` fed from `source` / `entity`, titled after the data (unless the kind brings a title). */
export const createWidget = (entry: CatalogEntry, source: PickerSource, entity: EntityMeta | undefined, ctx: QueryContext = {}): DashboardWidget => {
  const widget = entry.create()
  const query = defaultQuery(source, entry.type, entity, ctx)
  if (!query) return widget
  const title = autoTitle(query, entity)
  return { ...widget, ...(!localText(widget.title) && title ? { title } : {}), queries: [query] }
}
