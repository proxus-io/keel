import { ACTIONS } from '../../actions/actions'
import { crit } from '../../api/criteria'
import type { ActionMeta, Criteria, EntityMeta, GroupResult, KanbanMeta, MemberMeta, QueryRequest, Row, SortSpec, StateMachineMeta } from '../../api/types'
import { CAN_WRITE, memberByName, type ListColumn } from '../../model'

/** One column of a board: an enum value (state captions and colors come from the state machine when the member is a state member). */
export interface KanbanColumn {
  /** Enum name (criteria, transitions, WIP limits). */
  name: string
  /** Enum number (rows carry the member as this number). */
  number: number
  caption: string
  color?: string
  wipLimit?: number
}

/** How a card changes column: a state machine transition, a plain save of the member, or not at all. */
export type MoveMode = { kind: 'transition'; machine: StateMachineMeta } | { kind: 'update' } | { kind: 'none' }

/** A resolved board: the grouping member, its columns and how moves are made for this caller. */
export interface Board {
  meta: KanbanMeta
  member: MemberMeta
  columns: KanbanColumn[]
  mode: MoveMode
}

/** The boards of an entity the client can render (a readable enum member with values; lists of keyed entities only). */
export const boardsOf = (entity: EntityMeta): KanbanMeta[] =>
  entity.key ? (entity.kanbans ?? []).filter((b) => (memberByName(entity, b.member)?.enumValues?.length ?? 0) > 0) : []

/** The board to open first: `requested` (URL `?board=`), else the stored choice, else the default board, else none (the grid). */
export const initialBoard = (entity: EntityMeta, requested: string | null | undefined, stored: string | null | undefined): string | null => {
  const boards = boardsOf(entity)
  const known = (name: string | null | undefined) => (name && boards.some((b) => b.name === name) ? name : null)
  if (requested === GRID) return null
  if (known(requested)) return requested!
  if (stored === GRID) return null
  return known(stored) ?? boards.find((b) => b.default)?.name ?? null
}

/** Stored / URL value for "the grid". */
export const GRID = 'grid'

/** The state machine whose state member is `member`, if any. */
export const machineOf = (entity: EntityMeta, member: MemberMeta): StateMachineMeta | undefined =>
  member.stateMachine ? entity.stateMachines?.find((m) => m.id === member.stateMachine) : undefined

/** Resolves a board for the caller: columns in enum order and the move mode allowed by meta (the server re-checks every move). */
export const resolveBoard = (entity: EntityMeta, meta: KanbanMeta): Board | null => {
  const member = memberByName(entity, meta.member)
  if (!member?.enumValues?.length) return null
  const machine = machineOf(entity, member)
  const columns = member.enumValues.map((v) => {
    const state = machine?.states.find((s) => s.value === v.name)
    const limit = meta.wipLimits[v.name]
    return {
      name: v.name,
      number: v.value,
      caption: state?.caption ?? v.caption,
      ...(state?.color ? { color: state.color } : {}),
      ...(limit !== undefined ? { wipLimit: limit } : {}),
    }
  })
  const mode: MoveMode = machine
    ? transitionsTo(entity, machine).length > 0
      ? { kind: 'transition', machine }
      : { kind: 'none' }
    : member.canWrite && entity.operations.write
      ? { kind: 'update' }
      : { kind: 'none' }
  return { meta, member, columns, mode }
}

const transitionsTo = (entity: EntityMeta, machine: StateMachineMeta): ActionMeta[] =>
  (entity.actions ?? []).filter((a) => a.transition?.machine === machine.id).sort((a, b) => a.order - b.order)

/** The column of a row (its member value as number or enum name), or undefined. */
export const columnOf = (board: Board, row: Row): KanbanColumn | undefined => {
  const value = row[board.member.name]
  return board.columns.find((c) => c.number === value || c.name === value)
}

/**
 * The transition that moves a card from `from` to `to`: the first one in declaration order whose source states include `from` and whose
 * target is `to`. When the object was loaded (`object` carries `$actions`, the server evaluated permissions and guards) it must be listed.
 */
export const transitionFor = (entity: EntityMeta, board: Board, from: string, to: string, object?: Row | null): ActionMeta | undefined => {
  if (board.mode.kind !== 'transition') return undefined
  const allowed = object?.[ACTIONS]
  return transitionsTo(entity, board.mode.machine).find(
    (a) => a.transition?.to === to && !!a.transition?.from.includes(from) && (!Array.isArray(allowed) || allowed.includes(a.id)),
  )
}

/**
 * Whether a card may be dropped on column `to`: never on its own column; transitions need a matching transition (guards and permissions
 * are known once the object is loaded); plain updates need a writable member and, once loaded, a writable object (`$canWrite`).
 */
export const canMove = (entity: EntityMeta, board: Board, row: Row, to: KanbanColumn, object?: Row | null): boolean => {
  const from = columnOf(board, row)
  if (!from || from.name === to.name) return false
  switch (board.mode.kind) {
    case 'transition':
      return !!transitionFor(entity, board, from.name, to.name, object)
    case 'update':
      return object ? object[CAN_WRITE] !== false : true
    default:
      return false
  }
}

/** Whether any card of the board can move at all for this caller (drag handles and the "Move to" menu). */
export const boardMovable = (board: Board): boolean => board.mode.kind !== 'none'

/** The fields a column query selects: key, display, grouping member and card members (references by their display path). */
export const cardFields = (entity: EntityMeta, board: Board): string[] => {
  const fields = new Set<string>()
  if (entity.key) fields.add(entity.key)
  if (entity.display) fields.add(entity.display)
  fields.add(board.member.name)
  for (const c of cardColumns(entity, board)) fields.add(c.field)
  return [...fields]
}

/** Card members as list columns (a reference shows its display path when readable). */
export const cardColumns = (entity: EntityMeta, board: Board): ListColumn[] =>
  board.meta.cardMembers.flatMap((name) => {
    const m = memberByName(entity, name)
    if (!m || !m.canRead) return []
    const path = m.reference && m.lookupPath ? m.lookupPath : null
    return [
      {
        id: name,
        field: path ?? name,
        caption: m.caption,
        member: m,
        dataType: path ? 'string' : m.dataType,
        isReferencePath: !!path,
        sortable: m.sortable,
        groupable: m.groupable,
        filterable: m.filterable,
      },
    ]
  })

/** The rows request of one column: the list filter AND member = value, the list sort, a page of `take` cards. */
export const columnRequest = (
  entity: EntityMeta,
  board: Board,
  column: KanbanColumn,
  filter: Criteria | null,
  sort: readonly SortSpec[],
  take: number,
): QueryRequest => {
  const request: QueryRequest = {
    filter: crit.and(filter, crit.eq(board.member.name, column.number)),
    select: cardFields(entity, board),
    take,
  }
  const order = sort.length > 0 ? sort : entity.display ? [{ field: entity.display }] : []
  if (order.length > 0) request.sort = order.map((s) => (s.desc ? { field: s.field, desc: true } : { field: s.field }))
  return request
}

/** The counts request of a board (one group per column value). */
export const countsRequest = (entity: EntityMeta, board: Board, filter: Criteria | null): QueryRequest => ({
  ...(filter ? { filter } : {}),
  groupBy: board.member.name,
  aggregates: entity.key ? [{ field: entity.key, fn: 'count' }] : [],
})

/** Card counts per column name from a groups result (group keys are enum numbers or names). */
export const columnCounts = (board: Board, groups: readonly GroupResult[] | undefined): Record<string, number> => {
  const counts: Record<string, number> = {}
  for (const g of groups ?? []) {
    const column = board.columns.find((c) => c.number === g.key || c.name === g.key)
    if (column) counts[column.name] = (counts[column.name] ?? 0) + g.count
  }
  return counts
}

/** WIP state of a column: over the limit (warning), at it, or below / unlimited. */
export const wipState = (column: KanbanColumn, count: number | undefined): 'over' | 'full' | 'ok' => {
  if (column.wipLimit === undefined || count === undefined) return 'ok'
  return count > column.wipLimit ? 'over' : count === column.wipLimit ? 'full' : 'ok'
}

/** Rows of a column with pending (optimistic) moves applied: moved-away cards removed, moved-in cards first. */
export const withPendingMoves = (
  rows: readonly Row[],
  column: KanbanColumn,
  pending: ReadonlyMap<string, { to: string; row: Row }>,
  keyOf: (row: Row) => string,
): Row[] => {
  const incoming = [...pending.entries()].filter(([, m]) => m.to === column.name).map(([, m]) => m.row)
  const incomingKeys = new Set(incoming.map(keyOf))
  return [...incoming, ...rows.filter((r) => !pending.has(keyOf(r)) && !incomingKeys.has(keyOf(r)))]
}
