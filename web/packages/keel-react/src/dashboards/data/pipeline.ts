// Results of a widget as the renderer sees them: expression queries evaluated over all query results (hidden ones included), hidden
// queries dropped, transformations applied. Used by the canvas (after the live merge), the editor preview and the data table.
// CONTRACT (stub: the engine implements this export with exactly this signature).

import type { DashboardWidget } from '../model/doc'
import type { QueryResult } from '../model/wire'
import type { TransformIssue } from '../transform'

export const processResults = (_widget: DashboardWidget, results: QueryResult[] | undefined): { results: QueryResult[] | undefined; issues: TransformIssue[] } =>
  ({ results, issues: [] })
