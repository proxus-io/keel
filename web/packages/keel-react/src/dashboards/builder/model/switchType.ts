// Visualization switch: change a widget's kind while keeping what still fits (title, links, field config, transformations, queries the
// new kind can show, options the new kind knows). Expression queries compute in the browser from the others and are always kept.

import type { MetaDocument } from '../../../api/types'
import { findEntity } from '../../../model'
import type { DashboardWidget, WidgetQuery } from '../../model/doc'
import type { CatalogEntry, PickerSource, WidgetSource } from './catalog'
import { defaultQuery } from './queryFactory'

type ServerQuery = Exclude<WidgetQuery, { source: 'expression' }>

const pickerOf = (s: ServerQuery['source']): PickerSource => (s === 'latest' ? 'objectSeries' : s)
const isServer = (q: WidgetQuery): q is ServerQuery => q.source !== 'expression'

export const switchType = (widget: DashboardWidget, entry: CatalogEntry, meta: MetaDocument | undefined): DashboardWidget => {
  const fresh = entry.create()
  const queries = widget.queries ?? []
  const servers = queries.filter(isServer)
  const expressions = queries.filter((q) => !isServer(q))
  const fits = (q: ServerQuery) => entry.sources.includes(q.source as WidgetSource)
  let nextQueries: WidgetQuery[] | undefined
  if (entry.sources.includes('none') && entry.sources.length === 1) nextQueries = undefined
  else if (servers.length > 0 && servers.every(fits)) nextQueries = queries
  else {
    // Rebuild from the first query's entity with a source the new kind can show (same ref, so expressions keep their operand).
    const first = servers[0]
    const entityId = first && 'entity' in first ? first.entity : undefined
    const entity = entityId ? findEntity(meta, entityId) : undefined
    const param = first && 'ids' in first && first.ids && !Array.isArray(first.ids) ? first.ids.param
      : first && 'id' in first && typeof first.id === 'object' ? first.id.param : undefined
    const candidates = entry.sources.filter((s): s is Exclude<WidgetSource, 'none'> => s !== 'none')
    const preferred = first && candidates.includes(first.source as Exclude<WidgetSource, 'none'>) ? first.source : candidates[0]
    const rebuilt = preferred ? defaultQuery(pickerOf(preferred), entry.type, entity, { objectParam: param }) : undefined
    nextQueries = rebuilt
      ? [{ ...rebuilt, ref: first?.ref ?? rebuilt.ref, ...(first?.hidden && expressions.length ? { hidden: true } : {}) }, ...expressions]
      : fresh.queries
  }
  const known = fresh.options ?? {}
  const kept = Object.fromEntries(Object.entries(widget.options ?? {}).filter(([k]) => k in known))
  const options = { ...known, ...kept }
  return {
    ...fresh,
    type: entry.type as DashboardWidget['type'],
    ...(widget.title !== undefined ? { title: widget.title } : {}),
    ...(widget.description !== undefined ? { description: widget.description } : {}),
    ...(widget.time ? { time: widget.time } : {}),
    ...(widget.fieldConfig ? { fieldConfig: widget.fieldConfig } : {}),
    ...(widget.links ? { links: widget.links } : {}),
    ...(widget.crossFilter !== undefined ? { crossFilter: widget.crossFilter } : {}),
    ...(widget.transformations?.length && nextQueries?.length ? { transformations: widget.transformations } : {}),
    queries: nextQueries,
    options: Object.keys(options).length ? options : undefined,
  }
}
