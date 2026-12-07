import type { SortingState } from '@tanstack/react-table'
import type { AggregateFn, Criteria, MemberMeta, ViewVariantState } from '../../api/types'
import type { ListColumn } from '../../model'
import type { ColumnFilter, ColumnFilters } from './filterModel'
import { restoreFilter, storeFilter } from './filterBuilder/filterStore'
import type { FilterGroup, FilterScope } from './filterBuilder/filterTree'
import { allowedAggregates, clampWidth, emptyLayout, MAX_TOTALS, orderedColumns, type GridLayout } from './gridLayout'

/** The parts of a list's UI state a variant saves and restores. */
export interface ListState {
  sorting: SortingState
  visibility: Record<string, boolean>
  filters: ColumnFilters
  search: string
  groupBy: string | null
  /** Widths, order, frozen columns and footer totals (absent: the view's defaults). */
  layout?: GridLayout
  /** The advanced (AND / OR / NOT) filter tree (absent / null: none). */
  advanced?: FilterGroup | null
}

/**
 * Captures the list state as a variant state. Sort is stored by field path (what the server validates), columns by id in column
 * order with their visibility, column filters and the advanced filter tree as opaque UI models; `filter` is the compiled criteria
 * (validated by the server, recomputed from the column filters, advanced filter and search when applied).
 */
export function captureState(state: ListState, columns: readonly ListColumn[], filter: Criteria | null): ViewVariantState {
  const layout = state.layout ?? emptyLayout()
  const totals = layout.totals
  const sort = state.sorting.flatMap((s) => {
    const column = columns.find((c) => c.id === s.id)
    return column ? [{ field: column.field, desc: s.desc }] : []
  })
  return {
    v: 1,
    filter,
    search: state.search,
    sort,
    groupBy: state.groupBy,
    columns: orderedColumns(columns, layout).map((c) => {
      const width = layout.sizing[c.id]
      const pin = layout.pinning.start.includes(c.id) ? 'left' : layout.pinning.end.includes(c.id) ? 'right' : undefined
      return { id: c.id, visible: state.visibility[c.id] !== false, ...(width !== undefined ? { width: clampWidth(width) } : {}), ...(pin ? { pin } : {}) }
    }),
    columnFilters: Object.fromEntries(Object.entries(state.filters).filter(([id]) => columns.some((c) => c.id === id))),
    ...(state.advanced ? { advancedFilter: storeFilter(state.advanced) } : {}),
    ...(totals ? { totals: columns.flatMap((c) => { const fn = totals[c.id]; return fn ? [{ field: c.field, fn }] : [] }).slice(0, MAX_TOTALS) } : {}),
  }
}

/**
 * Applies a variant state to the current columns: unknown columns, sorts on unknown fields, filters of unknown columns and totals of
 * unknown fields are dropped (the view or the caller's permissions may have changed since the variant was saved); columns the variant does not mention
 * keep their default visibility. Conditions of the advanced filter on fields no longer offered (`fields`) are dropped too.
 */
export function applyState(
  state: ViewVariantState,
  columns: readonly ListColumn[],
  defaults: Record<string, boolean>,
  fields: readonly MemberMeta[] = [],
  scope?: FilterScope,
): ListState {
  const visibility: Record<string, boolean> = { ...defaults }
  for (const c of state.columns ?? []) if (columns.some((col) => col.id === c.id) && c.visible !== undefined) visibility[c.id] = c.visible
  const sorting = (state.sort ?? []).flatMap((s) => {
    const column = columns.find((c) => c.field === s.field)
    return column ? [{ id: column.id, desc: !!s.desc }] : []
  })
  const filters: ColumnFilters = {}
  for (const [id, f] of Object.entries(state.columnFilters ?? {}))
    if (columns.some((c) => c.id === id) && isColumnFilter(f)) filters[id] = f
  const groupBy = state.groupBy && columns.some((c) => c.field === state.groupBy && c.groupable) ? state.groupBy : null
  const advanced = restoreFilter(state.advancedFilter, fields, scope)
  return { sorting, visibility, filters, search: state.search ?? '', groupBy, layout: applyLayout(state, columns), advanced }
}

/** Widths (clamped), order, frozen columns and totals of a variant; unknown columns and disallowed aggregates are dropped. */
function applyLayout(state: ViewVariantState, columns: readonly ListColumn[]): GridLayout {
  const layout = emptyLayout()
  for (const c of state.columns ?? []) {
    if (!columns.some((col) => col.id === c.id) || layout.order.includes(c.id)) continue
    layout.order.push(c.id)
    if (typeof c.width === 'number' && Number.isFinite(c.width)) layout.sizing[c.id] = clampWidth(c.width)
    if (c.pin === 'left') layout.pinning.start.push(c.id)
    if (c.pin === 'right') layout.pinning.end.push(c.id)
  }
  if (Array.isArray(state.totals)) {
    const totals: Record<string, AggregateFn> = {}
    for (const spec of state.totals.slice(0, MAX_TOTALS)) {
      const column = columns.find((c) => c.field === spec.field)
      if (column && allowedAggregates(column).includes(spec.fn)) totals[column.id] = spec.fn
    }
    layout.totals = totals
  }
  return layout
}

const KINDS = new Set(['text', 'range', 'in', 'bool', 'ref', 'null'])
const isColumnFilter = (value: unknown): value is ColumnFilter =>
  typeof value === 'object' && value !== null && KINDS.has((value as { kind?: unknown }).kind as string)
