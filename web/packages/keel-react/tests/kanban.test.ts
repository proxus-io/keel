import { describe, expect, it } from 'vitest'
import { ACTIONS } from '../src/actions/actions'
import type { ActionMeta, EntityMeta, KanbanMeta, StateMachineMeta } from '../src/api/types'
import { CAN_WRITE } from '../src/model'
import {
  boardsOf,
  canMove,
  cardColumns,
  cardFields,
  columnCounts,
  columnOf,
  columnRequest,
  countsRequest,
  GRID,
  initialBoard,
  resolveBoard,
  transitionFor,
  wipState,
  withPendingMoves,
  type Board,
} from '../src/views/kanban/kanbanModel'
import { product } from './fixtures'

const byStatus: KanbanMeta = { name: 'Status', caption: 'Status', member: 'Status', cardMembers: ['Price', 'CategoryId', 'Nope'], wipLimits: { Active: 2 }, default: false }
const entity: EntityMeta = { ...product, kanbans: [byStatus] }

const machineId = 'Inventory.Product.StateMachine.Status'
const machine: StateMachineMeta = {
  id: machineId,
  name: 'Status',
  member: 'Status',
  initial: 'Draft',
  states: [
    { value: 'Draft', number: 0, caption: 'Taslak', color: 'gray', final: false },
    { value: 'Active', number: 1, caption: 'Aktif', color: 'green', final: false },
    { value: 'Discontinued', number: 2, caption: 'Kaldırıldı', color: 'red', final: true },
  ],
}
const transition = (name: string, from: string[], to: string, order = 0): ActionMeta => ({
  id: `${machineId}.${name}`, name, caption: name, selection: 'multiple', kind: 'simple', requiredOperation: 'write', order,
  transition: { machine: machineId, from, to, requireReason: false },
})
const activate = transition('Activate', ['Draft'], 'Active', 0)
const retire = transition('Retire', ['Draft', 'Active'], 'Discontinued', 1)
const stateful: EntityMeta = {
  ...entity,
  members: entity.members.map((m) => (m.name === 'Status' ? { ...m, stateMachine: machineId, canWrite: false } : m)),
  stateMachines: [machine],
  actions: [retire, activate],
}

const board = (e: EntityMeta): Board => resolveBoard(e, byStatus)!
const col = (b: Board, name: string) => b.columns.find((c) => c.name === name)!

describe('kanban boards', () => {
  it('lists renderable boards and picks the URL, stored or default board', () => {
    expect(boardsOf(entity).map((b) => b.name)).toEqual(['Status'])
    expect(boardsOf({ ...entity, key: null })).toEqual([])
    expect(boardsOf({ ...entity, kanbans: [{ ...byStatus, member: 'Name' }] })).toEqual([])
    const withDefault: EntityMeta = { ...entity, kanbans: [byStatus, { ...byStatus, name: 'Other', default: true }] }
    expect(initialBoard(withDefault, undefined, null)).toBe('Other')
    expect(initialBoard(withDefault, 'Status', 'Other')).toBe('Status')
    expect(initialBoard(withDefault, undefined, 'Status')).toBe('Status')
    expect(initialBoard(withDefault, GRID, 'Status')).toBeNull()
    expect(initialBoard(withDefault, undefined, GRID)).toBeNull()
    expect(initialBoard(withDefault, 'Unknown', null)).toBe('Other')
    expect(initialBoard(entity, undefined, null)).toBeNull()
  })

  it('builds columns in enum order with state captions, colors and WIP limits', () => {
    expect(board(entity).columns).toEqual([
      { name: 'Draft', number: 0, caption: 'Draft' },
      { name: 'Active', number: 1, caption: 'Active', wipLimit: 2 },
      { name: 'Discontinued', number: 2, caption: 'Discontinued' },
    ])
    expect(board(entity).mode.kind).toBe('update')
    expect(board(stateful).columns[1]).toEqual({ name: 'Active', number: 1, caption: 'Aktif', color: 'green', wipLimit: 2 })
    expect(board(stateful).mode.kind).toBe('transition')
  })

  it('offers no moves without write access or transitions', () => {
    const readOnly: EntityMeta = { ...entity, members: entity.members.map((m) => (m.name === 'Status' ? { ...m, canWrite: false } : m)) }
    expect(board(readOnly).mode.kind).toBe('none')
    expect(board({ ...entity, operations: { ...entity.operations, write: false } }).mode.kind).toBe('none')
    expect(board({ ...stateful, actions: [] }).mode.kind).toBe('none')
    expect(canMove(readOnly, board(readOnly), { Id: 'a', Status: 0 }, col(board(readOnly), 'Active'))).toBe(false)
  })

  it('moves plain enums anywhere but the own column, unless the loaded object is read-only', () => {
    const b = board(entity)
    const row = { Id: 'a', Status: 0 }
    expect(canMove(entity, b, row, col(b, 'Draft'))).toBe(false)
    expect(canMove(entity, b, row, col(b, 'Discontinued'))).toBe(true)
    expect(canMove(entity, b, row, col(b, 'Active'), { ...row, [CAN_WRITE]: true })).toBe(true)
    expect(canMove(entity, b, row, col(b, 'Active'), { ...row, [CAN_WRITE]: false })).toBe(false)
    expect(canMove(entity, b, { Id: 'x', Status: 9 }, col(b, 'Active'))).toBe(false)
  })

  it('moves state members only along transitions the caller may run (guards once loaded)', () => {
    const b = board(stateful)
    const draft = { Id: 'a', Status: 0 }
    const active = { Id: 'b', Status: 'Active' }
    expect(transitionFor(stateful, b, 'Draft', 'Active')?.name).toBe('Activate')
    expect(canMove(stateful, b, draft, col(b, 'Active'))).toBe(true)
    expect(canMove(stateful, b, active, col(b, 'Draft'))).toBe(false)
    expect(canMove(stateful, b, active, col(b, 'Discontinued'))).toBe(true)
    // The server evaluated the guard: Activate is not listed in $actions.
    expect(canMove(stateful, b, draft, col(b, 'Active'), { ...draft, [ACTIONS]: [retire.id] })).toBe(false)
    expect(canMove(stateful, b, draft, col(b, 'Discontinued'), { ...draft, [ACTIONS]: [retire.id] })).toBe(true)
    expect(columnOf(b, active)?.name).toBe('Active')
  })

  it('queries one column with the list filter and counts every column with one grouped request', () => {
    const b = board(entity)
    const filter = { field: 'Name', op: 'contains', value: 'x' } as const
    const request = columnRequest(entity, b, col(b, 'Active'), filter, [], 25)
    expect(request).toEqual({
      filter: { and: [filter, { field: 'Status', op: 'eq', value: 1 }] },
      select: ['Id', 'Name', 'Status', 'Price', 'Category.Name'],
      take: 25,
      sort: [{ field: 'Name' }],
    })
    expect(columnRequest(entity, b, col(b, 'Draft'), null, [{ field: 'Price', desc: true }], 10).sort).toEqual([{ field: 'Price', desc: true }])
    expect(countsRequest(entity, b, null)).toEqual({ groupBy: 'Status', aggregates: [{ field: 'Id', fn: 'count' }] })
    expect(columnCounts(b, [{ key: 1, count: 3, aggregates: {} }, { key: 'Draft', count: 2, aggregates: {} }, { key: 7, count: 9, aggregates: {} }]))
      .toEqual({ Active: 3, Draft: 2 })
    expect(cardFields(entity, b)).toEqual(['Id', 'Name', 'Status', 'Price', 'Category.Name'])
    expect(cardColumns(entity, b).map((c) => [c.id, c.field, c.isReferencePath])).toEqual([['Price', 'Price', false], ['CategoryId', 'Category.Name', true]])
  })

  it('signals WIP limits and applies pending moves optimistically', () => {
    const b = board(entity)
    expect(wipState(col(b, 'Active'), 3)).toBe('over')
    expect(wipState(col(b, 'Active'), 2)).toBe('full')
    expect(wipState(col(b, 'Active'), 1)).toBe('ok')
    expect(wipState(col(b, 'Draft'), 99)).toBe('ok')
    const a = { Id: 'a', Status: 0 }
    const c = { Id: 'c', Status: 1 }
    const pending = new Map([['a', { to: 'Active', row: a }]])
    const key = (r: Record<string, unknown>) => String(r.Id)
    expect(withPendingMoves([a], col(b, 'Draft'), pending, key)).toEqual([])
    expect(withPendingMoves([c], col(b, 'Active'), pending, key)).toEqual([a, c])
    // The refetched column already holds the moved card: shown once.
    expect(withPendingMoves([{ ...a, Status: 1 }, c], col(b, 'Active'), pending, key)).toEqual([a, c])
  })
})
