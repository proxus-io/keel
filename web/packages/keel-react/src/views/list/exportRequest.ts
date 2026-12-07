import { errorMessage, KeelApiError } from '../../api/client'
import type { Criteria, EntityMeta, QueryRequest, SortSpec } from '../../api/types'
import type { ListColumn } from '../../model'
import { t } from '../../i18n/i18n'
import { formatNumber } from '../../format'

/**
 * The export request of a list's current state: its filter (column filters + search + variant) and sort, and the visible columns
 * as `select` — without calculated members (not stored), `[Sensitive]` members (never exported) and latest-value columns of time series
 * (not row data). Null when nothing is exportable.
 */
export const exportRequest = (
  columns: readonly ListColumn[],
  visibility: Record<string, boolean>,
  filter: Criteria | null | undefined,
  sort: readonly SortSpec[],
): Pick<QueryRequest, 'filter' | 'sort' | 'select'> | null => {
  const select = columns
    .filter((c) => visibility[c.id] !== false && !c.member.calculated && !c.member.sensitive && !c.series)
    .map((c) => c.field)
  if (select.length === 0) return null
  return { select: [...new Set(select)], ...(filter ? { filter } : {}), ...(sort.length > 0 ? { sort: [...sort] } : {}) }
}

/** Whether the export action is offered: regular entities whose meta grants it. */
export const canExport = (entity: EntityMeta): boolean => entity.kind === 'entity' && entity.operations.export === true

/** User-facing message of a failed export (the row limit names the limit). */
export const exportErrorMessage = (error: unknown): string =>
  error instanceof KeelApiError && error.problem?.code === 'export.tooManyRows'
    ? t('export.tooManyRows', { max: error.problem.maxRows !== undefined ? formatNumber(error.problem.maxRows, 'int64') : t('export.limitReached') })
    : errorMessage(error)

/** Saves a blob as a file through a temporary object URL. */
export const saveFile = (blob: Blob, fileName: string): void => {
  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = fileName
  a.rel = 'noopener'
  document.body.appendChild(a)
  a.click()
  a.remove()
  setTimeout(() => URL.revokeObjectURL(url), 30_000)
}
