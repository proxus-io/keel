// The builder's widget catalog: the registered widget definitions (registry.ts) win; built-in kinds not (yet) registered fall back to
// these entries, so the picker always offers the v1 widgets. Data-first suggestions rank widget kinds by data source.

import type { DashboardWidget, WidgetType } from '../../model/doc'
import type { WidgetDefinition } from '../../registry'

export type WidgetSource = WidgetDefinition['sources'][number]

/** The data sources of the "Add widget" picker (static = no data: text, image, links, clock). */
export type PickerSource = 'entity' | 'telemetry' | 'objectSeries' | 'alarms' | 'static'

export interface CatalogEntry {
  type: string
  /** Translation key of the caption. */
  label: string
  sources: WidgetSource[]
  defaultSize: { w: number; h: number }
  create: () => DashboardWidget
  /** Registered definition (renderer available); null = fallback entry. */
  definition: WidgetDefinition | null
}

const builtIn: { type: WidgetType; sources: WidgetSource[]; w: number; h: number }[] = [
  { type: 'timeseries', sources: ['telemetry', 'objectSeries'], w: 12, h: 8 },
  { type: 'stat', sources: ['entity', 'telemetry', 'latest', 'objectSeries'], w: 6, h: 4 },
  { type: 'gauge', sources: ['latest', 'telemetry', 'objectSeries', 'entity'], w: 6, h: 6 },
  { type: 'bargauge', sources: ['latest', 'telemetry', 'entity'], w: 8, h: 6 },
  { type: 'state', sources: ['latest', 'objectSeries'], w: 6, h: 4 },
  { type: 'statetimeline', sources: ['objectSeries', 'telemetry'], w: 12, h: 6 },
  { type: 'bar', sources: ['entity', 'telemetry'], w: 12, h: 8 },
  { type: 'pie', sources: ['entity'], w: 8, h: 8 },
  { type: 'table', sources: ['entity', 'latest', 'telemetry'], w: 12, h: 8 },
  { type: 'list', sources: ['entity'], w: 12, h: 8 },
  { type: 'alarms', sources: ['alarms'], w: 12, h: 8 },
  { type: 'markdown', sources: ['none'], w: 8, h: 4 },
  { type: 'image', sources: ['none'], w: 6, h: 6 },
  { type: 'links', sources: ['none'], w: 6, h: 4 },
  { type: 'clock', sources: ['none'], w: 6, h: 4 },
]

/** Preferred widget kinds per picker source, best first (data shape → chart: single value, time, categories, rows). */
export const SOURCE_RANKING: Record<PickerSource, string[]> = {
  entity: ['stat', 'bar', 'pie', 'table', 'list', 'gauge', 'bargauge'],
  telemetry: ['timeseries', 'stat', 'gauge', 'bargauge', 'statetimeline', 'bar', 'table'],
  objectSeries: ['timeseries', 'stat', 'gauge', 'state', 'statetimeline', 'bargauge', 'table'],
  alarms: ['alarms'],
  static: ['markdown', 'clock', 'image', 'links'],
}

/** Widget sources a picker source feeds. */
export const sourceKinds = (source: PickerSource): WidgetSource[] =>
  source === 'static' ? ['none'] : source === 'objectSeries' ? ['objectSeries', 'latest'] : [source]

/** Every widget kind: registered definitions first by type, then fallbacks for unregistered built-ins. */
export const widgetCatalog = (registered: readonly WidgetDefinition[]): CatalogEntry[] => {
  const byType = new Map(registered.map((d) => [d.type, d]))
  const entries: CatalogEntry[] = builtIn.map((b) => {
    const d = byType.get(b.type)
    return d
      ? { type: d.type, label: d.label, sources: d.sources, defaultSize: d.defaultSize, create: d.create, definition: d }
      : { type: b.type, label: `dashbuild.widget.${b.type}`, sources: b.sources, defaultSize: { w: b.w, h: b.h }, create: () => ({ type: b.type }), definition: null }
  })
  for (const d of registered) {
    if (!builtIn.some((b) => b.type === d.type)) {
      entries.push({ type: d.type, label: d.label, sources: d.sources, defaultSize: d.defaultSize, create: d.create, definition: d })
    }
  }
  return entries
}

/** Widget kinds that can show `source`, ranked (preferred kinds first, then the rest by catalog order). */
export const suggestWidgets = (catalog: readonly CatalogEntry[], source: PickerSource): CatalogEntry[] => {
  const kinds = sourceKinds(source)
  const ranking = SOURCE_RANKING[source]
  const fitting = catalog.filter((e) => e.sources.some((s) => kinds.includes(s)))
  const rank = (e: CatalogEntry) => {
    const i = ranking.indexOf(e.type)
    return i < 0 ? ranking.length + catalog.indexOf(e) : i
  }
  return [...fitting].sort((a, b) => rank(a) - rank(b))
}

/** Widget kinds that accept the same queries as `type` (visualization switcher keeps queries for these). */
export const compatibleKinds = (catalog: readonly CatalogEntry[], widget: DashboardWidget): CatalogEntry[] => {
  // Expression queries derive from the others: any kind showing those shows them too.
  const used = new Set((widget.queries ?? []).filter((q) => q.source !== 'expression').map((q) => q.source as WidgetSource))
  if (used.size === 0) return catalog.filter((e) => e.sources.includes('none'))
  return catalog.filter((e) => [...used].every((s) => e.sources.includes(s)))
}
