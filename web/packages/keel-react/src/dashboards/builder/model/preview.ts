// The builder preview's request to POST /api/dashboards/query: one widget's server queries (hidden ones included: expression queries
// read them) with the dashboard time, the variables' default values and (context dashboards) the chosen preview object.

import type { DashboardDoc, DashboardWidget } from '../../model/doc'
import { ALL_VARIABLE_VALUE, type DashboardQueryRequest, type DashboardQueryResponse, type QueryResult } from '../../model/wire'

/** Pixel widths are rounded so small resizes do not refetch. */
export const WIDTH_STEP = 50

/**
 * Default values of the variables (the preview's stand-in for the viewer's variable bar): object 'all' = ALL_VARIABLE_VALUE, 'first' =
 * the first readable object (`firstIds`, looked up by the builder; "all" until known when the variable offers it).
 */
export const defaultVariables = (doc: DashboardDoc, firstIds: Readonly<Record<string, string>> = {}): Record<string, string[]> => {
  const values: Record<string, string[]> = {}
  for (const v of doc.variables ?? []) {
    if (v.kind === 'text' && v.default) values[v.name] = [v.default]
    else if (v.kind === 'choice' && v.default?.length) values[v.name] = v.default
    else if (v.kind === 'object') {
      if (Array.isArray(v.default) && v.default.length) values[v.name] = v.default
      else if (v.default === 'all') values[v.name] = [ALL_VARIABLE_VALUE]
      else if (firstIds[v.name]) values[v.name] = [firstIds[v.name]!]
      else if (v.includeAll) values[v.name] = [ALL_VARIABLE_VALUE]
    }
  }
  return values
}

export const previewRequest = (
  doc: DashboardDoc,
  id: string,
  widget: DashboardWidget,
  width: number,
  contextId?: string | null,
  firstIds: Readonly<Record<string, string>> = {},
): DashboardQueryRequest | null => {
  const rounded = Math.max(WIDTH_STEP, Math.round(width / WIDTH_STEP) * WIDTH_STEP)
  // Same rule as the canvas (data/requests.ts widgetItems): hidden queries are fetched, expression queries run in the browser.
  const queries = (widget.queries ?? [])
    .filter((q) => q.source !== 'expression')
    .map((query) => ({ widget: id, width: rounded, query, ...(widget.time ? { time: widget.time } : {}) }))
  if (queries.length === 0) return null
  const { from, to, zone } = doc.time
  const variables = defaultVariables(doc, firstIds)
  return {
    time: { from, ...(to ? { to } : {}), ...(zone ? { zone } : {}) },
    ...(Object.keys(variables).length ? { variables } : {}),
    ...(doc.context && contextId ? { context: { entity: doc.context.entity, id: contextId } } : {}),
    queries,
  }
}

/** The widget's raw results in the order of its server queries, hidden ones included (data/pipeline.ts processResults drops those). */
export const widgetResults = (response: DashboardQueryResponse | undefined, id: string, widget: DashboardWidget): QueryResult[] | undefined => {
  if (!response) return undefined
  const mine = response.results.filter((r) => r.widget === id)
  return (widget.queries ?? []).filter((q) => q.source !== 'expression').flatMap((q) => mine.filter((r) => r.ref === q.ref))
}
