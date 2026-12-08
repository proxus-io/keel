// Data of the selected widget for the editors (field pickers, autocomplete, the transformation debug view): the same debounced request
// as the panel preview (so both share one cached query), the raw results of every server query (hidden ones included), the frames the
// transformations start from (expression queries evaluated, hidden queries dropped) and each transformation step.

import { useDebouncedValue } from '@mantine/hooks'
import { useMeta } from '../../../api/hooks'
import { useDashboardQuery } from '../../api/hooks'
import { withEnumCaptions } from '../../data/enumCaptions'
import { processResults } from '../../data/pipeline'
import type { DashboardDoc, DashboardWidget } from '../../model/doc'
import type { DashboardQueryRequest, QueryResult } from '../../model/wire'
import { transformSteps, type TransformStep } from '../../transform'
import { previewRequest, widgetResults } from '../model/preview'

const QUERY_DEBOUNCE_MS = 300

/** Runs an engine call; a failure (or an engine not there yet) yields `fallback` instead of breaking the editor. */
export const safely = <T>(run: () => T, fallback: T): T => {
  try {
    return run()
  } catch {
    return fallback
  }
}

export interface PreviewData {
  /** Raw results of the server queries in query order, hidden ones included (undefined while loading). */
  raw: QueryResult[] | undefined
  /** Input of the first transformation: expression queries evaluated, hidden queries dropped. */
  input: QueryResult[] | undefined
  /** One step per transformation (empty without data or transformations). */
  steps: TransformStep[]
}

export const previewData = (widget: DashboardWidget, raw: QueryResult[] | undefined): PreviewData => {
  if (!raw) return { raw, input: undefined, steps: [] }
  const { transformations, ...plain } = widget
  const input = safely(() => processResults(plain, raw).results, raw.filter((r) => !widget.queries?.some((q) => q.ref === r.ref && q.hidden))) ?? []
  const steps = transformations?.length ? safely(() => transformSteps(transformations, input), []) : []
  return { raw, input, steps }
}

export const usePreviewResults = ({ doc, id, widget, width, contextId, firstIds }: {
  doc: DashboardDoc
  id: string
  widget: DashboardWidget
  /** Width of the preview area (rounded to 50 px like the preview, so the request matches its cache key). */
  width: number
  contextId: string | null
  firstIds: Readonly<Record<string, string>>
}): PreviewData => {
  const request = width > 0 ? previewRequest(doc, id, widget, width, contextId, firstIds) : null
  const [debouncedText] = useDebouncedValue(request ? JSON.stringify(request) : '', QUERY_DEBOUNCE_MS)
  const query = useDashboardQuery(debouncedText ? (JSON.parse(debouncedText) as DashboardQueryRequest) : null)
  const meta = useMeta().data
  // Enum captions first, like the canvas: transformations and pickers see "North", not 1.
  return previewData(widget, withEnumCaptions(widgetResults(query.data, id, widget), meta))
}
