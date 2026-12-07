import { describe, expect, it } from 'vitest'
import {
  ACTIONS,
  serverActions,
  stateMachinesOf,
  stateOf,
  transitionEnabled,
  transitionRequest,
  transitionsOf,
} from '../src/actions/actions'
import type { ActionMeta, EntityMeta, StateMachineMeta } from '../src/api/types'
import { actionCaption } from '../src/views/detail/history'
import { product } from './fixtures'

const machineId = 'Inventory.PurchaseOrder.StateMachine.Status'
const machine: StateMachineMeta = {
  id: machineId,
  name: 'Status',
  member: 'Status',
  initial: 'Draft',
  states: [
    { value: 'Draft', number: 0, caption: 'Draft', color: 'gray', final: false },
    { value: 'Ordered', number: 1, caption: 'Ordered', color: 'blue', final: false },
    { value: 'Cancelled', number: 3, caption: 'Cancelled', color: 'red', final: true },
  ],
}
const transition = (name: string, from: string[], to: string, extra: Partial<ActionMeta> = {}): ActionMeta => ({
  id: `${machineId}.${name}`, name, caption: name, selection: 'multiple', kind: 'simple', requiredOperation: 'write', order: 0,
  transition: { machine: machineId, from, to, requireReason: false }, ...extra,
})
const order = transition('Order', ['Draft'], 'Ordered', { order: 0 })
const cancel = transition('Cancel', ['Draft', 'Ordered'], 'Cancelled', {
  order: 3, confirmation: 'Cancel this order?', transition: { machine: machineId, from: ['Draft', 'Ordered'], to: 'Cancelled', requireReason: true },
})
const plain: ActionMeta = { id: 'Inventory.PurchaseOrder.Print', name: 'Print', caption: 'Print', selection: 'single', kind: 'simple', requiredOperation: 'read', order: 1 }
const po: EntityMeta = { ...product, id: 'Inventory.PurchaseOrder', key: 'Id', actions: [cancel, plain, order], stateMachines: [machine] }

describe('state machines', () => {
  it('keeps transitions out of the toolbar and lists them per machine in declaration order', () => {
    expect(serverActions(po).map((a) => a.name)).toEqual(['Print'])
    expect(transitionsOf(po, machineId).map((a) => a.name)).toEqual(['Order', 'Cancel'])
    expect(transitionsOf(po, 'Other')).toEqual([])
    expect(stateMachinesOf(po)).toEqual([machine])
    expect(stateMachinesOf(product)).toEqual([])
  })

  it('finds states by enum name', () => {
    expect(stateOf(machine, 'Ordered')?.color).toBe('blue')
    expect(stateOf(machine, 1)?.value).toBe('Ordered')
    expect(stateOf(machine, 'Nope')).toBeUndefined()
    expect(stateOf(machine, 2)).toBeUndefined()
    expect(stateOf(machine, null)).toBeUndefined()
  })

  it('enables a transition only when every target is in a source state and listed in $actions', () => {
    const draft = { Id: 'a', Status: 0 }
    const ordered = { Id: 'b', Status: 1 }
    expect(transitionEnabled(order, [], machine)).toBe(false)
    expect(transitionEnabled(order, [draft], machine)).toBe(true)
    expect(transitionEnabled(order, [draft, ordered], machine)).toBe(false)
    expect(transitionEnabled(cancel, [draft, ordered], machine)).toBe(true)
    // The server evaluated the guard for a loaded object: not listed ⇒ disabled although the state matches.
    expect(transitionEnabled(order, [{ ...draft, [ACTIONS]: [cancel.id] }], machine)).toBe(false)
    expect(transitionEnabled(order, [{ ...draft, [ACTIONS]: [order.id] }], machine)).toBe(true)
    // Rows without the state member (column hidden) are left to the server.
    expect(transitionEnabled(order, [{ Id: 'c' }], machine)).toBe(true)
    // Enum names work too; an unknown value never matches.
    expect(transitionEnabled(order, [{ Id: 'd', Status: 'Draft' }], machine)).toBe(true)
    expect(transitionEnabled(order, [{ Id: 'e', Status: 7 }], machine)).toBe(false)
    expect(transitionEnabled(plain, [draft], machine)).toBe(false)
  })

  it('sends the ids and the trimmed reason', () => {
    expect(transitionRequest(po, [{ Id: 'a' }, { Id: 'b' }], '  Supplier withdrew ')).toEqual({ ids: ['a', 'b'], reason: 'Supplier withdrew' })
    expect(transitionRequest(po, [{ Id: 'a' }], '   ')).toEqual({ ids: ['a'] })
    expect(transitionRequest(po, [{ Id: 'a' }])).toEqual({ ids: ['a'] })
  })

  it('shows transition captions in the history', () => {
    expect(actionCaption(order.id, po)).toBe('Order')
    expect(actionCaption(`${machineId}.Reopen`, po)).toBe(`${machineId}.Reopen`)
  })
})
