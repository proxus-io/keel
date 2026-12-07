import { QueryClient } from '@tanstack/react-query'
import { describe, expect, it, vi } from 'vitest'
import { KeelApiError, type KeelClient } from '../src/api/client'
import type { MetaDocument } from '../src/api/types'
import { backoffDelay, connectLive, parseChange, type LiveEvent, type LiveStatus } from '../src/live/connect'
import { registerEditing } from '../src/live/editing'
import { applyInvalidation, cachedVersionOf, planInvalidation } from '../src/live/invalidate'

const meta = {
  roles: [],
  administrative: false,
  navigation: [],
  entities: [
    { id: 'Inventory.Product', members: [{ name: 'CategoryId', reference: 'Inventory.Category' }], collections: [{ name: 'Movements', entityId: 'Inventory.StockMovement' }] },
    { id: 'Inventory.Category', members: [{ name: 'Name' }] },
    { id: 'Inventory.StockMovement', members: [{ name: 'ProductId', reference: 'Inventory.Product' }] },
  ],
} as unknown as MetaDocument

const change = (entity: string, op: 'create' | 'update' | 'delete', ids: string[] | null, versions: string[] | null = null, self = false): LiveEvent => ({
  type: 'change',
  change: { entity, op, ids, versions, self },
})

const none = () => null
const clean = () => false

describe('planInvalidation', () => {
  it('invalidates lists of the entity and of entities referencing it, and owners via collections', () => {
    const plan = planInvalidation([change('Inventory.Category', 'update', ['c1'], ['5'])], meta, none, clean)
    expect(plan.lists.sort()).toEqual(['Inventory.Category', 'Inventory.Product'])
    expect(plan.objects).toEqual([['Inventory.Category', 'c1']])
    const movement = planInvalidation([change('Inventory.StockMovement', 'create', ['m1'], ['9'])], meta, none, clean)
    expect(movement.objects).toEqual([['Inventory.Product', null]]) // owners' $counts; a created object is not cached yet
    expect(movement.lists.sort()).toEqual(['Inventory.StockMovement'])
  })

  it('skips objects whose cached version already matches (own save) and handles entity-wide events', () => {
    const plan = planInvalidation([change('Inventory.Category', 'update', ['c1', 'c2'], ['5', '6'], true)], meta,
      (_, id) => (id === 'c1' ? '5' : '4'), clean)
    expect(plan.objects).toEqual([['Inventory.Category', 'c2']])
    const wide = planInvalidation([change('Inventory.Category', 'update', null)], meta, none, clean)
    expect(wide.objects).toEqual([['Inventory.Category', null]])
    expect(wide.owned).toEqual([['Inventory.Category', null]])
  })

  it('never refetches a dirty form: it is notified instead; reset refetches everything', () => {
    const plan = planInvalidation([change('Inventory.Category', 'update', ['c1'], ['5']), change('Inventory.Category', 'delete', ['c2'])], meta,
      none, (_, id) => id === 'c1' || id === 'c2')
    expect(plan.objects).toEqual([])
    expect(plan.remote).toEqual([['Inventory.Category', 'c1', 'update'], ['Inventory.Category', 'c2', 'delete']])
    expect(planInvalidation([{ type: 'reset', reason: 'overflow' }], meta, none, clean).all).toBe(true)
  })
})

describe('applyInvalidation', () => {
  const seed = () => {
    const qc = new QueryClient()
    qc.setQueryData(['keel', 'entity', 'Inventory.Category', 'object', 'c1'], { Id: 'c1', $version: '5' })
    qc.setQueryData(['keel', 'entity', 'Inventory.Category', 'object', 'c2'], { Id: 'c2', $version: '5' })
    qc.setQueryData(['keel', 'entity', 'Inventory.Category', 'rows', {}], { rows: [] })
    qc.setQueryData(['keel', 'entity', 'Inventory.Category', 'new'], {})
    qc.setQueryData(['keel', 'entity', 'Inventory.Tag', 'collection', 'Inventory.Category', 'c1', 'Tags', 'rows', {}], { rows: [] })
    return qc
  }
  const stale = (qc: QueryClient) =>
    qc.getQueryCache().getAll().filter((q) => q.state.isInvalidated).map((q) => q.queryKey.slice(2, 6).join('/')).sort()

  it('invalidates clean objects, lists and owned collections; leaves dirty forms (and their collections) and create forms alone', async () => {
    const qc = seed()
    const onRemoteChange = vi.fn()
    const unregister = registerEditing('Inventory.Category', 'c1', { isDirty: () => true, onRemoteChange })
    const plan = planInvalidation([change('Inventory.Category', 'update', ['c1', 'c2'], ['6', '6'])], meta, cachedVersionOf(qc))
    await applyInvalidation(qc, plan)
    expect(onRemoteChange).toHaveBeenCalledWith('update')
    expect(stale(qc)).toEqual(['Inventory.Category/object/c2', 'Inventory.Category/rows/[object Object]'])
    await applyInvalidation(qc, planInvalidation([{ type: 'reset', reason: 'x' }], meta, none))
    expect(stale(qc)).not.toContain('Inventory.Category/object/c1')
    expect(stale(qc)).not.toContain('Inventory.Category/new')
    unregister()
    await applyInvalidation(qc, planInvalidation([change('Inventory.Category', 'update', ['c1'], ['7'])], meta, cachedVersionOf(qc)))
    expect(stale(qc)).toContain('Inventory.Category/object/c1')
    expect(stale(qc)).toContain('Inventory.Tag/collection/Inventory.Category/c1')
  })
})

describe('parseChange', () => {
  it('accepts the wire shape only', () => {
    expect(parseChange('{"entity":"A.B","op":"update","ids":["1"],"versions":["2"],"self":false}')).toEqual({
      entity: 'A.B', op: 'update', ids: ['1'], versions: ['2'], self: false,
    })
    expect(parseChange('{"entity":"A.B","op":"drop","ids":null,"versions":null,"self":false}')).toBeNull()
    expect(parseChange('{"entity":"A.B","op":"update","ids":null,"versions":["2"],"self":false}')).toBeNull()
    expect(parseChange('nope')).toBeNull()
  })
})

const sseResponse = (text: string) => new Response(new Blob([text]).stream(), { headers: { 'Content-Type': 'text/event-stream' } })

describe('connectLive', () => {
  it('backs off 1 s → 30 s with ±20 % jitter', () => {
    expect([0, 1, 2, 3, 4, 5, 6].map((a) => backoffDelay(a, () => 0.5))).toEqual([1000, 2000, 4000, 8000, 16000, 30000, 30000])
    expect(backoffDelay(0, () => 0)).toBe(800)
    expect(backoffDelay(0, () => 1)).toBe(1200)
  })

  it('emits changes, resets after every reconnect, reconnects at once on reauth, honours Retry-After and stops on 401', async () => {
    const responses: Array<() => Promise<Response>> = [
      async () => sseResponse('event: hello\ndata: {}\n\nevent: change\nid: 1\ndata: {"entity":"A.B","op":"create","ids":["x"],"versions":["1"],"self":true}\n\nevent: reauth\ndata: {}\n\n'),
      async () => sseResponse('event: hello\ndata: {}\n\nevent: reset\ndata: {"reason":"overflow"}\n\n'),
      async () => { const e = new KeelApiError(429, undefined, '429'); e.retryAfterSeconds = 60; throw e },
      async () => { throw new KeelApiError(401, undefined, '401') },
    ]
    const client = { openEvents: () => responses.shift()!() } as unknown as KeelClient
    const events: LiveEvent[] = []
    const statuses: LiveStatus[] = []
    const sleeps: number[] = []
    await connectLive(client, {
      signal: new AbortController().signal,
      onEvent: (e) => events.push(e),
      onStatus: (s) => statuses.push(s),
      random: () => 0.5,
      sleep: async (ms) => { sleeps.push(ms) },
    })
    expect(events).toEqual([
      { type: 'change', change: { entity: 'A.B', op: 'create', ids: ['x'], versions: ['1'], self: true } },
      { type: 'reset', reason: 'reconnect' },
      { type: 'reset', reason: 'server' },
    ])
    expect(sleeps).toEqual([1000, 60000]) // stream ended normally, then Retry-After; reauth reconnected without waiting
    expect(statuses.at(-1)).toBe('off')
  })
})
