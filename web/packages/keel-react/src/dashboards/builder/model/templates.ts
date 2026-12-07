// Starter templates of the empty list page, built from the caller's metadata at runtime: each picks the first suitable telemetry /
// series / business entity and skips widgets whose data is not available (null = the template cannot be built for this caller).

import type { EntityMeta, MetaDocument } from '../../../api/types'
import type { DashboardDoc, WidgetQuery } from '../../model/doc'
import type { CatalogEntry, PickerSource } from './catalog'
import { addWidget, emptyDoc } from './docOps'
import { autoTitle, createWidget, ensureObjectVariable, groupMembers, groupPath, hasAlarms, objectEntities, seriesEntities, telemetryEntities } from './queryFactory'

export type TemplateId = 'plant' | 'machine' | 'kpis'
export const TEMPLATE_IDS: readonly TemplateId[] = ['plant', 'machine', 'kpis']

interface Step {
  type: string
  source: PickerSource
  entity?: EntityMeta
  size: { w: number; h: number }
  tweak?: (query: WidgetQuery) => WidgetQuery
}

const build = (title: string, catalog: readonly CatalogEntry[], steps: Step[], start?: (doc: DashboardDoc) => DashboardDoc): DashboardDoc | null => {
  let doc = start ? start(emptyDoc(title)) : emptyDoc(title)
  let added = 0
  for (const step of steps) {
    const entry = catalog.find((e) => e.type === step.type)
    if (!entry) continue
    let param: string | undefined
    if (step.source === 'objectSeries' && step.entity) {
      const ensured = ensureObjectVariable(doc, step.entity)
      doc = ensured.doc
      param = ensured.name
    }
    const widget = createWidget(entry, step.source, step.entity, { objectParam: param })
    if (step.source !== 'static' && !widget.queries?.length) continue
    const queries = step.tweak && widget.queries ? widget.queries.map(step.tweak) : widget.queries
    // Re-titled after the tweak (e.g. the pie groups by another member than the default query).
    const title = queries?.[0] ? autoTitle(queries[0], step.entity) : undefined
    const tweaked = { ...widget, ...(title ? { title } : {}), ...(queries ? { queries } : {}) }
    doc = addWidget(doc, tweaked, step.size).doc
    added++
  }
  return added > 0 ? doc : null
}

/** Plant overview: KPI stat + trend of the first telemetry signal (else of the first object series) + active alarms. */
const plant = (meta: MetaDocument | undefined, title: string, catalog: readonly CatalogEntry[]) => {
  const telemetry = telemetryEntities(meta)[0]
  const series = telemetry ? undefined : seriesEntities(meta)[0]
  const source: PickerSource = telemetry ? 'telemetry' : 'objectSeries'
  const entity = telemetry ?? series
  const steps: Step[] = entity
    ? [
        { type: 'stat', source, entity, size: { w: 6, h: 5 } },
        { type: 'timeseries', source, entity, size: { w: 18, h: 10 } },
      ]
    : []
  if (hasAlarms(meta)) steps.push({ type: 'alarms', source: 'alarms', size: { w: 24, h: 8 } })
  return build(title, catalog, steps)
}

/** Machine detail: a context dashboard of the first entity with series (opened from its detail view): gauge, state timeline, table. */
const machine = (meta: MetaDocument | undefined, title: string, catalog: readonly CatalogEntry[]) => {
  const entity = seriesEntities(meta)[0]
  if (!entity) return null
  const second = entity.series?.[1]?.name
  const steps: Step[] = [
    { type: 'gauge', source: 'objectSeries', entity, size: { w: 8, h: 7 } },
    {
      type: 'statetimeline',
      source: 'objectSeries',
      entity,
      size: { w: 16, h: 7 },
      tweak: (q) => (second && q.source === 'objectSeries' ? { ...q, series: [{ field: second, fn: 'last' }] } : q),
    },
    { type: 'table', source: 'objectSeries', entity, size: { w: 24, h: 8 }, tweak: (q) => (q.source === 'latest' ? { ...q, series: undefined } : q) },
  ]
  return build(title, catalog, steps, (doc) => ({ ...doc, context: { entity: entity.id } }))
}

/** Business KPIs: count stat (vs previous period), bar and pie by the first groupable members of the first business entity. */
const kpis = (meta: MetaDocument | undefined, title: string, catalog: readonly CatalogEntry[]) => {
  const entities = objectEntities(meta)
  const entity = entities.find((e) => groupMembers(e).length > 0) ?? entities[0]
  if (!entity) return null
  const groups = groupMembers(entity)
  const pieGroup = groups[1] ? groupPath(groups[1]) : undefined
  const steps: Step[] = [{ type: 'stat', source: 'entity', entity, size: { w: 6, h: 5 } }]
  if (groups.length > 0) {
    steps.push({ type: 'bar', source: 'entity', entity, size: { w: 18, h: 10 } })
    steps.push({
      type: 'pie',
      source: 'entity',
      entity,
      size: { w: 12, h: 9 },
      tweak: (q) => (pieGroup && q.source === 'entity' ? { ...q, groupBy: pieGroup } : q),
    })
  }
  return build(title, catalog, steps)
}

const builders: Record<TemplateId, (meta: MetaDocument | undefined, title: string, catalog: readonly CatalogEntry[]) => DashboardDoc | null> = {
  plant,
  machine,
  kpis,
}

/** The template's document for this caller's metadata, or null when no data fits. */
export const buildTemplate = (id: TemplateId, meta: MetaDocument | undefined, title: string, catalog: readonly CatalogEntry[]): DashboardDoc | null =>
  builders[id](meta, title, catalog)

export const isTemplateId = (value: unknown): value is TemplateId => typeof value === 'string' && (TEMPLATE_IDS as readonly string[]).includes(value)
