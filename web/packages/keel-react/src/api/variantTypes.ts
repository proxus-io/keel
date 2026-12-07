// Wire types of history, saved list variants and view diff layers (split out of types.ts).
import type { AggregateSpec, Criteria } from './criteriaTypes'

/** One change of a history entry: a member value (raw old/new, or masked), or the ids of a link change. */
export interface HistoryChange {
  member?: string
  old?: unknown
  new?: unknown
  /** `[Sensitive]` member: changed, value hidden. */
  masked?: boolean
  collection?: string
  ids?: string[]
  /** An attachment added (`added`) or removed: its file name. */
  attachment?: string
  added?: boolean
}

export interface HistoryEntry {
  id: string
  at: string
  op: 'create' | 'update' | 'delete' | 'link' | 'unlink' | 'action'
  user: { id: string; name: string }
  reason: string | null
  traceId: string | null
  action: string | null
  /** The changed object's entity: the object itself or one of its aggregated parts. */
  entityId: string
  objectId: string
  changes: HistoryChange[]
}

/** GET /data/{entity}/{id}/history: newest first; `references` holds captions of readable referenced / linked objects. */
export interface HistoryPage {
  entries: HistoryEntry[]
  references: Record<string, Record<string, string | null>>
  next: string | null
}

export type ExportFormat = 'csv' | 'xlsx'

export interface AffectedResult {
  affected: number
}

export const aggregateKey = (spec: AggregateSpec): string => {
  const fn = spec.fn.charAt(0).toUpperCase() + spec.fn.slice(1)
  return `${fn}(${spec.field})`
}

/** Saved list state of a view variant (server-validated: filter / sort / groupBy fields must be readable). */
export interface ViewVariantState {
  v: 1
  filter?: Criteria | null
  search?: string
  sort?: { field: string; desc?: boolean }[]
  groupBy?: string | null
  /** Columns in display order; `width` is a user-resized width (40..1000), `pin` a frozen column. */
  columns?: { id: string; visible?: boolean; width?: number; pin?: 'left' | 'right' }[]
  /** Opaque UI model of the column filters (keyed by column id). */
  columnFilters?: Record<string, unknown>
  /** Footer totals (max 32), computed server-side over the whole filtered set; validated like query aggregates. */
  totals?: AggregateSpec[]
  /** Opaque UI model of the advanced (AND / OR / NOT) filter: a flat node list (the compiled criteria is part of `filter`). */
  advancedFilter?: { v: 1; nodes: Record<string, unknown>[] }
}

/** A saved list view variant of the signed-in user. */
export interface ViewVariant {
  id: string
  name: string
  isDefault: boolean
  state: ViewVariantState
  version: number
}

/** One op of a view diff layer (see Keel.Runtime ViewDiffJson). */
export type ViewOp =
  | { op: 'insertAfter'; anchor: string; node: Record<string, unknown> }
  | { op: 'insertFirst'; parent: string; node: Record<string, unknown> }
  | { op: 'move'; id: string; parent?: string; after?: string | null }
  | { op: 'remove'; id: string }
  | { op: 'replace'; id: string; node: Record<string, unknown> }
  | { op: 'setProp'; id: string; prop: string; value: unknown }

export type ViewLayerKind = 'tenant' | 'role' | 'user'

/** A stored view diff layer. */
export interface ViewLayer {
  viewId: string
  layer: ViewLayerKind
  scope: string
  ops: ViewOp[]
  version: number
}
