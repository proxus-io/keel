import type { AggregateFn, AggregateSpec } from '../../api/types'
import { isNumeric, type ListColumn } from '../../model'

/** Width limits of a column in px (the server's variant and view validation use the same range). */
export const MIN_WIDTH = 40
export const MAX_WIDTH = 1000
/** Footer totals per list (server `VariantStateJson.MaxTotals`). */
export const MAX_TOTALS = 32

export type PinSide = 'start' | 'end'

/**
 * The user's column layout of a list: resized widths, display order, frozen columns and footer totals, all keyed by column id.
 * Saved in variants (and on the device for the current view); empty parts mean "the view's default".
 */
export interface GridLayout {
  /** User widths (overrides of the view / data-type default). */
  sizing: Record<string, number>
  /** Column ids in display order; empty = view order. Columns it does not mention keep their view position. */
  order: string[]
  /** Frozen columns per side, in display order. */
  pinning: { start: string[]; end: string[] }
  /** Footer total per column id. Undefined = the view's default totals (meta `summaries`). */
  totals?: Record<string, AggregateFn>
}

export const emptyLayout = (): GridLayout => ({ sizing: {}, order: [], pinning: { start: [], end: [] } })

export const clampWidth = (width: number): number => Math.min(MAX_WIDTH, Math.max(MIN_WIDTH, Math.round(width)))

/**
 * Aggregates a column's footer may use (mirrors the server check): count always (reference columns: count only, they show a
 * display text); sum/avg numeric members; min/max sortable members that are not json/boolean/guid.
 */
export const allowedAggregates = (column: ListColumn): AggregateFn[] => {
  if (column.series) return [] // a latest-value column is not a member: the server has nothing to total
  if (column.isReferencePath || column.member.reference) return ['count']
  const fns: AggregateFn[] = ['count']
  if (isNumeric(column.dataType) && !column.member.isKey) fns.push('sum', 'avg')
  if (column.sortable && !['json', 'boolean', 'guid'].includes(column.dataType)) fns.push('min', 'max')
  return fns
}

/** The effective footer totals: the user's, else the view's defaults; only allowed aggregates of known columns. */
export const effectiveTotals = (columns: readonly ListColumn[], layout: GridLayout): Record<string, AggregateFn> => {
  const source = layout.totals ?? Object.fromEntries(columns.flatMap((c) => (c.summary ? [[c.id, c.summary]] : [])))
  const result: Record<string, AggregateFn> = {}
  for (const column of columns) {
    const fn = source[column.id]
    if (fn && allowedAggregates(column).includes(fn) && Object.keys(result).length < MAX_TOTALS) result[column.id] = fn
  }
  return result
}

/** Aggregate specs of the footer query for the visible columns (by field path, as the server resolves them). */
export const totalsSpecs = (columns: readonly ListColumn[], totals: Record<string, AggregateFn>): AggregateSpec[] =>
  columns.flatMap((c) => (totals[c.id] ? [{ field: c.field, fn: totals[c.id]! }] : []))

/**
 * A saved order applied to the current columns: known ids keep their saved order; a column the saved order does not mention
 * (added to the view later) is placed after its predecessor in the view order, or first.
 */
export const mergeOrder = (saved: readonly string[], columns: readonly { id: string }[]): string[] => {
  const known = new Set(columns.map((c) => c.id))
  const result = saved.filter((id, i) => known.has(id) && saved.indexOf(id) === i)
  columns.forEach((column, i) => {
    if (result.includes(column.id)) return
    const before = i > 0 ? result.indexOf(columns[i - 1]!.id) : -1
    result.splice(before + 1, 0, column.id)
  })
  return result
}

/** Display order: the layout order, then frozen columns moved to their side (start first, end last). */
export const orderedColumns = <C extends { id: string }>(columns: readonly C[], layout: GridLayout): C[] => {
  const byId = new Map(columns.map((c) => [c.id, c]))
  const order = layout.order.length > 0 ? mergeOrder(layout.order, columns) : columns.map((c) => c.id)
  const { start, end } = layout.pinning
  const ids = [...start.filter((id) => byId.has(id)), ...order.filter((id) => !start.includes(id) && !end.includes(id)), ...end.filter((id) => byId.has(id))]
  return ids.map((id) => byId.get(id)!)
}

/** Moves a column one place left (-1) or right (+1) in the display order; frozen columns move within their side. */
export const moveColumn = (layout: GridLayout, columns: readonly ListColumn[], id: string, delta: -1 | 1): GridLayout => {
  const side = pinSide(layout, id)
  if (side) {
    const list = [...layout.pinning[side]]
    const from = list.indexOf(id)
    const to = from + delta
    if (to < 0 || to >= list.length) return layout
    list.splice(from, 1)
    list.splice(to, 0, id)
    return { ...layout, pinning: { ...layout.pinning, [side]: list } }
  }
  const order = mergeOrder(layout.order, columns)
  const pinned = new Set([...layout.pinning.start, ...layout.pinning.end])
  const from = order.indexOf(id)
  let to = from + delta
  while (to >= 0 && to < order.length && pinned.has(order[to]!)) to += delta
  if (from < 0 || to < 0 || to >= order.length) return layout
  order.splice(from, 1)
  order.splice(to, 0, id)
  return { ...layout, order }
}

/** Drag and drop: places `id` before `targetId` (or after it, when dragged from the left), moving between sides when needed. */
export const dropColumn = (layout: GridLayout, columns: readonly ListColumn[], id: string, targetId: string): GridLayout => {
  if (id === targetId) return layout
  const targetSide = pinSide(layout, targetId)
  const unpinned = pin(layout, id, false)
  if (targetSide) {
    const list = unpinned.pinning[targetSide].filter((c) => c !== id)
    const at = list.indexOf(targetId)
    const from = layout.pinning[targetSide].indexOf(id)
    list.splice(from >= 0 && from < at + 1 ? at + 1 : at, 0, id)
    return { ...unpinned, pinning: { ...unpinned.pinning, [targetSide]: list } }
  }
  const order = mergeOrder(unpinned.order, columns)
  const from = order.indexOf(id)
  order.splice(from, 1)
  const at = order.indexOf(targetId)
  order.splice(from <= at ? at + 1 : at, 0, id)
  return { ...unpinned, order }
}

export const pinSide = (layout: GridLayout, id: string): PinSide | false =>
  layout.pinning.start.includes(id) ? 'start' : layout.pinning.end.includes(id) ? 'end' : false

/** Freezes a column at a side (appended to it) or unfreezes it (`false`). */
export const pin = (layout: GridLayout, id: string, side: PinSide | false): GridLayout => {
  const start = layout.pinning.start.filter((c) => c !== id)
  const end = layout.pinning.end.filter((c) => c !== id)
  if (side === 'start') start.push(id)
  if (side === 'end') end.push(id)
  return { ...layout, pinning: { start, end } }
}

/** Sticky offsets (px) of frozen columns among `ids` (display order), given each column's width and a leading fixed width. */
export const pinOffsets = (
  ids: readonly string[],
  widthOf: (id: string) => number,
  pinning: GridLayout['pinning'],
  lead = 0,
): Map<string, { side: PinSide; offset: number; edge: boolean }> => {
  const result = new Map<string, { side: PinSide; offset: number; edge: boolean }>()
  const start = ids.filter((id) => pinning.start.includes(id))
  const end = ids.filter((id) => pinning.end.includes(id))
  let offset = lead
  start.forEach((id, i) => {
    result.set(id, { side: 'start', offset, edge: i === start.length - 1 })
    offset += widthOf(id)
  })
  offset = 0
  for (let i = end.length - 1; i >= 0; i--) {
    const id = end[i]!
    result.set(id, { side: 'end', offset, edge: i === 0 })
    offset += widthOf(id)
  }
  return result
}

/** Inline style of a frozen header / body / footer cell (`position: sticky` at its offset); undefined for other cells. */
export const stickyStyle = (pinned: { side: PinSide; offset: number } | undefined) =>
  pinned ? (pinned.side === 'start' ? { insetInlineStart: pinned.offset } : { insetInlineEnd: pinned.offset }) : undefined

/** A layout read from device storage or older code: anything malformed is dropped (widths clamped, ids deduplicated). */
export const normalizeLayout = (raw: unknown): GridLayout => {
  const layout = emptyLayout()
  if (typeof raw !== 'object' || raw === null) return layout
  const r = raw as Partial<Record<keyof GridLayout, unknown>>
  const ids = (value: unknown): string[] =>
    Array.isArray(value) ? [...new Set(value.filter((v): v is string => typeof v === 'string'))].slice(0, 200) : []
  if (typeof r.sizing === 'object' && r.sizing !== null)
    for (const [id, width] of Object.entries(r.sizing as Record<string, unknown>))
      if (typeof width === 'number' && Number.isFinite(width)) layout.sizing[id] = clampWidth(width)
  layout.order = ids(r.order)
  const pinning = (typeof r.pinning === 'object' && r.pinning !== null ? r.pinning : {}) as Record<string, unknown>
  layout.pinning.start = ids(pinning.start)
  layout.pinning.end = ids(pinning.end).filter((id) => !layout.pinning.start.includes(id))
  if (typeof r.totals === 'object' && r.totals !== null) {
    const fns = new Set<AggregateFn>(['count', 'sum', 'min', 'max', 'avg'])
    layout.totals = Object.fromEntries(
      Object.entries(r.totals as Record<string, unknown>).filter((e): e is [string, AggregateFn] => fns.has(e[1] as AggregateFn)).slice(0, MAX_TOTALS),
    )
  }
  return layout
}
