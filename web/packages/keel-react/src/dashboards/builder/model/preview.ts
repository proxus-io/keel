// The builder preview's request to POST /api/dashboards/query: one widget's visible queries with the dashboard time, the variables'
// default values and (context dashboards) the chosen preview object.

import type { DashboardDoc, DashboardWidget } from '../../model/doc'
import type { DashboardQueryRequest, DashboardQueryResponse, QueryResult } from '../../model/wire'

/** Pixel widths are rounded so small resizes do not refetch. */
export const WIDTH_STEP = 50

/** Default values of the variables the client knows statically (object 'first' / 'all' are resolved by the server). */
export const defaultVariables = (doc: DashboardDoc): Record<string, string[]> => {
  const values: Record<string, string[]> = {}
  for (const v of doc.variables ?? []) {
    if (v.kind === 'text' && v.default) values[v.name] = [v.default]
    else if (v.kind === 'choice' && v.default?.length) values[v.name] = v.default
    else if (v.kind === 'object' && Array.isArray(v.default) && v.default.length) values[v.name] = v.default
  }
  return values
}

export const previewRequest = (
  doc: DashboardDoc,
  id: string,
  widget: DashboardWidget,
  width: number,
  contextId?: string | null,
): DashboardQueryRequest | null => {
  const rounded = Math.max(WIDTH_STEP, Math.round(width / WIDTH_STEP) * WIDTH_STEP)
  const queries = (widget.queries ?? [])
    .filter((q) => !q.hidden)
    .map((query) => ({ widget: id, width: rounded, query, ...(widget.time ? { time: widget.time } : {}) }))
  if (queries.length === 0) return null
  const { from, to, zone } = doc.time
  const variables = defaultVariables(doc)
  return {
    time: { from, ...(to ? { to } : {}), ...(zone ? { zone } : {}) },
    ...(Object.keys(variables).length ? { variables } : {}),
    ...(doc.context && contextId ? { context: { entity: doc.context.entity, id: contextId } } : {}),
    queries,
  }
}

/** The widget's results in the order of its (visible) queries. */
export const widgetResults = (response: DashboardQueryResponse | undefined, id: string, widget: DashboardWidget): QueryResult[] | undefined => {
  if (!response) return undefined
  const mine = response.results.filter((r) => r.widget === id)
  return (widget.queries ?? []).filter((q) => !q.hidden).flatMap((q) => mine.filter((r) => r.ref === q.ref))
}
