import { describe, expect, it } from 'vitest'
import { ifMatch, KeelApiError, KeelClient } from '../src/api/client'
import type { CollectionMeta, EntityMeta, MemberMeta, MetaDocument } from '../src/api/types'
import {
  childCreateSearch,
  collectionCount,
  entityCollections,
  fromParam,
  LINE_ID,
  lineMembers,
  linesBody,
  parseFrom,
  prefillDisplay,
  prefillFromSearch,
  splitCollectionErrors,
  toLineValues,
} from '../src/schema/collections'
import { product } from './fixtures'

const member = (name: string, extra: Partial<MemberMeta> = {}): MemberMeta => ({
  id: `Inventory.PurchaseOrderLine.${name}`,
  name,
  dataType: 'string',
  caption: name,
  order: 0,
  required: false,
  nullable: false,
  filterable: true,
  sortable: true,
  groupable: true,
  canRead: true,
  canWrite: true,
  canCreate: true,
  ...extra,
})

const line: EntityMeta = {
  id: 'Inventory.PurchaseOrderLine',
  name: 'PurchaseOrderLine',
  module: 'Inventory',
  caption: 'Purchase Order Line',
  kind: 'entity',
  key: 'Id',
  display: 'Id',
  navigationGroup: '',
  operations: { read: true, write: true, create: true, delete: true, navigate: false },
  members: [
    member('Id', { dataType: 'guid', isKey: true, readOnly: true, canWrite: false }),
    member('OrderId', { dataType: 'guid', reference: 'Inventory.PurchaseOrder', lookupPath: 'Order.Number' }),
    member('ProductId', { dataType: 'guid', reference: 'Inventory.Product', lookupPath: 'Product.Name' }),
    member('Quantity', { dataType: 'int32', rangeMin: 1, rangeMax: 100000 }),
    member('UnitPrice', { dataType: 'decimal', scale: 2 }),
    member('LineTotal', { dataType: 'decimal', readOnly: true, calculated: true, canWrite: false, canCreate: false }),
  ],
  listView: { id: 'PurchaseOrderLine.ListView', columns: ['ProductId', 'Quantity'] },
  detailView: {
    id: 'PurchaseOrderLine.DetailView',
    items: ['OrderId', 'ProductId', 'Quantity', 'UnitPrice', 'LineTotal'].map((n) => `Inventory.PurchaseOrderLine.${n}`),
  },
}

const lines: CollectionMeta = {
  id: 'Inventory.PurchaseOrder.Lines',
  name: 'Lines',
  caption: 'Lines',
  kind: 'aggregated',
  entityId: line.id,
  inverse: 'OrderId',
  order: 1,
}

const originals = [
  { Id: 'l1', OrderId: 'o1', ProductId: 'p1', Quantity: 2, UnitPrice: 10, LineTotal: 20 },
  { Id: 'l2', OrderId: 'o1', ProductId: 'p2', Quantity: 1, UnitPrice: 5, LineTotal: 5 },
  { Id: 'l3', OrderId: 'o1', ProductId: 'p3', Quantity: 4, UnitPrice: 1, LineTotal: 4 },
]

describe('aggregated lines', () => {
  const members = lineMembers(line, lines)

  it('shows the element members without key and inverse', () => {
    expect(members.map((m) => m.name)).toEqual(['ProductId', 'Quantity', 'UnitPrice', 'LineTotal'])
  })

  it('builds the body: new lines without key, changed members only, removed lines as $delete', () => {
    const values = originals.map((row) => toLineValues(line, members, row))
    expect(values[0]![LINE_ID]).toBe('l1')
    values[0]!.Quantity = 3 // changed
    values.splice(1, 1) // l2 removed
    const added = toLineValues(line, members, null)
    added.ProductId = 'p9'
    added.Quantity = 7
    values.push(added)
    const body = linesBody(line, lines, members, values, originals)
    expect(body.items).toEqual([{ Id: 'l1', Quantity: 3 }, { ProductId: 'p9', Quantity: 7, UnitPrice: 0 }, { Id: 'l2', $delete: true }])
    // Submitted index → form line (l3 unchanged and not sent; the deletion has no line).
    expect(body.rowOf).toEqual([0, 2, -1])
  })

  it('sends nothing for unchanged lines', () => {
    const values = originals.map((row) => toLineValues(line, members, row))
    expect(linesBody(line, lines, members, values, originals)).toEqual({ items: [], rowOf: [] })
  })

  it('maps "Lines[i].Member" and "Lines[i]" errors back to form lines; the rest stays with the owner', () => {
    const split = splitCollectionErrors(
      {
        'lines[1].productId': ['This product is already on the order.'],
        'Lines[0]': ['Line problem.'],
        'Lines[2]': ['Deleted line problem.'],
        Number: ['Required.'],
        '': ['Object level.'],
      },
      [{ name: 'Lines', members, rowOf: [0, 2, -1] }],
    )
    expect(split.cells).toEqual({ 'Lines.2.ProductId': 'This product is already on the order.' })
    expect(split.rows).toEqual({ Lines: { 0: ['Line problem.'] } })
    expect(split.rest).toEqual({ 'Lines[2]': ['Deleted line problem.'], Number: ['Required.'], '': ['Object level.'] })
  })
})

describe('collection navigation helpers', () => {
  const movements: CollectionMeta = {
    id: 'Inventory.Product.Movements',
    name: 'Movements',
    caption: 'Movements',
    kind: 'oneToMany',
    entityId: 'Inventory.StockMovement',
    inverse: 'ProductId',
    order: 1,
  }

  it('round-trips the from parameter', () => {
    expect(parseFrom(fromParam('Inventory.Product', 'abc'))).toEqual({ entityId: 'Inventory.Product', id: 'abc' })
    expect(parseFrom('nonsense')).toBeNull()
    expect(parseFrom(42)).toBeNull()
  })

  it('prefills the inverse and remembers the owner', () => {
    expect(childCreateSearch(movements, 'Inventory.Product', 'p1')).toEqual({ ProductId: 'p1', from: 'Inventory.Product/p1' })
  })

  it('takes only creatable reference members from the search', () => {
    expect(prefillFromSearch(line, { ProductId: 'p1', Quantity: '5', from: 'x/y', Unknown: 'z' })).toEqual({ ProductId: 'p1' })
    expect(prefillDisplay(line, { ProductId: 'p1' }, product, { Id: 'p1', Name: 'Widget' })).toEqual({ 'Product.Name': 'Widget' })
    expect(prefillDisplay(line, { ProductId: 'p2' }, product, { Id: 'p1', Name: 'Widget' })).toEqual({})
  })

  it('reads counts and orders collections whose element is known', () => {
    expect(collectionCount({ $counts: { Movements: 3 } }, 'Movements')).toBe(3)
    expect(collectionCount({}, 'Movements')).toBeUndefined()
    const tags: CollectionMeta = { ...movements, id: 'Inventory.Product.Tags', name: 'Tags', kind: 'manyToMany', inverse: undefined, entityId: line.id, order: 0 }
    const owner: EntityMeta = { ...product, collections: [movements, tags] }
    const meta = { roles: [], administrative: false, navigation: [], entities: [owner, line] } as MetaDocument
    expect(entityCollections(owner, meta).map((c) => c.collection.name)).toEqual(['Tags'])
  })
})

describe('concurrency (If-Match)', () => {
  const capture = () => {
    const calls: { url: string; init: RequestInit }[] = []
    const fetch = (async (url: string, init: RequestInit) => {
      calls.push({ url, init })
      if (init.method === 'PATCH' && (init.headers as Record<string, string>)['If-Match'] === '"old"') {
        return new Response(JSON.stringify({ status: 409, code: 'concurrency', detail: 'This record was changed by another user.' }), {
          status: 409,
          headers: { 'Content-Type': 'application/problem+json' },
        })
      }
      return new Response(JSON.stringify({ affected: 1, Id: 'x', $version: '2' }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }) as unknown as typeof globalThis.fetch
    return { calls, client: new KeelClient({ baseUrl: 'http://api/', fetch }) }
  }
  const header = (init: RequestInit) => (init.headers as Record<string, string>)['If-Match']

  it('quotes versions and omits the header without one', () => {
    expect(ifMatch('17')).toEqual({ 'If-Match': '"17"' })
    expect(ifMatch('"17"')).toEqual({ 'If-Match': '"17"' })
    expect(ifMatch(null)).toBeUndefined()
  })

  it('sends If-Match on patch, delete, link, unlink and single-target actions', async () => {
    const { calls, client } = capture()
    await client.patch('E', '1', { A: 1 }, '5')
    await client.delete('E', '1', '5')
    await client.link('E', '1', 'Tags', ['t1'], '5')
    await client.unlink('E', '1', 'Tags', ['t1'])
    await client.runAction('E.Go', { ids: ['1'] }, '5')
    await client.runAction('E.Go', { ids: ['1', '2'] }, '5')
    await client.collectionQuery('E', '1', 'Tags', { take: 10 })
    expect(calls.map((c) => [c.init.method, c.url, header(c.init)])).toEqual([
      ['PATCH', 'http://api/data/E/1', '"5"'],
      ['DELETE', 'http://api/data/E/1', '"5"'],
      ['POST', 'http://api/data/E/1/collections/Tags/link', '"5"'],
      ['POST', 'http://api/data/E/1/collections/Tags/unlink', undefined],
      ['POST', 'http://api/actions/E.Go', '"5"'],
      ['POST', 'http://api/actions/E.Go', undefined],
      ['POST', 'http://api/data/E/1/collections/Tags/query', undefined],
    ])
    expect(JSON.parse(String(calls[2]!.init.body))).toEqual({ ids: ['t1'] })
  })

  it('reports a version mismatch as a concurrency conflict', async () => {
    const { client } = capture()
    const error = await client.patch('E', '1', {}, 'old').catch((e: unknown) => e)
    expect(error).toBeInstanceOf(KeelApiError)
    expect((error as KeelApiError).isConcurrencyConflict).toBe(true)
    expect(new KeelApiError(409, { detail: 'Duplicate' }, '409').isConcurrencyConflict).toBe(false)
  })
})
