// Results of a widget as the renderer sees them: expression queries evaluated over all query results (hidden ones included), hidden
// queries dropped, transformations applied. Used by the canvas (after the live merge), the editor preview and the data table.

import { evaluateExpressions } from '../expr/expressions'
import type { DashboardWidget } from '../model/doc'
import type { QueryResult } from '../model/wire'
import { applyTransformations, type TransformIssue } from '../transform'

export const processResults = (widget: DashboardWidget, results: QueryResult[] | undefined): { results: QueryResult[] | undefined; issues: TransformIssue[] } => {
  if (!results) return { results, issues: [] }
  const evaluated = evaluateExpressions(widget, results)
  const hidden = new Set((widget.queries ?? []).filter((q) => q.hidden).map((q) => q.ref))
  const visible = hidden.size > 0 ? evaluated.filter((r) => !hidden.has(r.ref)) : evaluated
  return applyTransformations(widget.transformations, visible)
}
