import { describe, expect, it } from 'vitest'
import type { BulkResult } from '../src/api/bulkTypes'
import { KeelClient } from '../src/api/client'
import type { EntityMeta, MetaDocument } from '../src/api/types'
import { readOnlyMeta } from '../src/api/viewAs'
import {
  bulkMembers,
  bulkRequest,
  canBulkDelete,
  canBulkEdit,
  canClear,
  canSend,
  changedCount,
  newField,
  problemCount,
  type BulkDraft,
} from '../src/views/bulk/bulkModel'
import { product, sensorReading } from './fixtures'

/** The product fixture with bulk edit granted for Name, Price, Stock and ReleasedOn. */
const bulkProduct: EntityMeta = {
  ...product,
  operations: { ...product.operations, bulkEdit: true, bulkDelete: true },
  members: product.members.map((m) => (['Name', 'Price', 'Stock', 'ReleasedOn'].includes(m.name) ? { ...m, bulkEdit: true } : m)),
}

const draft = (over: Partial<BulkDraft> = {}): BulkDraft => ({
  op: 'edit',
  scope: 'selected',
  ids: ['a', 'b'],
  filter: null,
  fields: [],
  mode: 'allOrNothing',
  reason: '',
  ...over,
})

const member = (name: string) => bulkProduct.members.find((m) => m.name === name)!

describe('bulk model', () => {
  it('offers bulk edit only when meta grants it, and only the members the server marks', () => {
    expect(canBulkEdit(product)).toBe(false)
    expect(canBulkEdit(bulkProduct)).toBe(true)
    expect(canBulkDelete(bulkProduct)).toBe(true)
    expect(canBulkEdit({ ...sensorReading, operations: { ...sensorReading.operations, bulkEdit: true } })).toBe(false)
    expect(bulkMembers(bulkProduct).map((m) => m.name)).toEqual(['Name', 'Price', 'Stock', 'ReleasedOn'])
    const meta = { entities: [bulkProduct] } as unknown as MetaDocument
    expect(canBulkEdit(readOnlyMeta(meta).entities[0]!)).toBe(false) // view-as is read-only
  })

  it('builds the request: ids or all + filter, set values converted like a PATCH, clear as null, trimmed reason', () => {
    const fields = [
      { ...newField(member('Name')), value: 'Renamed' },
      { ...newField(member('ReleasedOn')), clear: true },
    ]
    expect(bulkRequest(bulkProduct, draft({ fields, reason: '  sale  ' }), false)).toEqual({
      ids: ['a', 'b'],
      set: { Name: 'Renamed', ReleasedOn: null },
      mode: 'allOrNothing',
      reason: 'sale',
    })
    const filter = { field: 'Stock', op: 'gt', value: 1 } as const
    expect(bulkRequest(bulkProduct, draft({ scope: 'all', filter, op: 'delete', mode: 'validOnly' }), true)).toEqual({
      all: true,
      filter,
      delete: true,
      mode: 'validOnly',
      dryRun: true,
    })
    expect(canClear(member('ReleasedOn'))).toBe(true)
    expect(canClear(member('Name'))).toBe(false)
  })

  it('needs a selection and (for edits) a member', () => {
    expect(canSend(draft())).toBe(false)
    expect(canSend(draft({ fields: [newField(member('Stock'))] }))).toBe(true)
    expect(canSend(draft({ ids: [], fields: [newField(member('Stock'))] }))).toBe(false)
    expect(canSend(draft({ ids: [], scope: 'all', fields: [newField(member('Stock'))] }))).toBe(true)
    expect(canSend(draft({ op: 'delete' }))).toBe(true)
  })

  it('posts to /data/{entity}/bulk and counts the outcome', async () => {
    const result: BulkResult = {
      status: 'rolledBack', mode: 'allOrNothing', dryRun: false, total: 3, updated: 2, unchanged: 0, failed: 1, stale: 0,
      forbidden: 0, notFound: 0, rows: [{ id: 'c', status: 'failed', messages: [{ member: 'Price', text: 'too low' }] }],
    }
    const calls: { url: string; body: unknown }[] = []
    const fetch = (async (url: string, init: RequestInit) => {
      calls.push({ url, body: JSON.parse(String(init.body)) })
      return new Response(JSON.stringify(result), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }) as unknown as typeof globalThis.fetch
    const client = new KeelClient({ baseUrl: 'http://api', fetch })
    const outcome = await client.bulk('Inventory.Product', { ids: ['c'], set: { Price: 1 } })
    expect(calls[0]!.url).toBe('http://api/data/Inventory.Product/bulk')
    expect(calls[0]!.body).toEqual({ ids: ['c'], set: { Price: 1 } })
    expect(problemCount(outcome)).toBe(1)
    expect(changedCount(outcome)).toBe(2)
  })
})
