import { describe, expect, it } from 'vitest'
import { fileNameOf, KeelClient } from '../src/api/client'
import type { EntityMeta, HistoryEntry, HistoryPage, MetaDocument } from '../src/api/types'
import { createDefaultRegistry } from '../src/registry/defaults'
import { HistoryPanel } from '../src/views/detail/HistoryPanel'
import { historyLines, mergePages, opLabel, partCaption } from '../src/views/detail/history'
import { product } from './fixtures'

const CAT_A = '0199a000-0000-7000-8000-00000000000a'
const CAT_B = '0199a000-0000-7000-8000-00000000000b'
const TAG = '0199a000-0000-7000-8000-0000000000t1'.replace('t1', 'c1')

const owner: EntityMeta = {
  ...product,
  collections: [{ id: 'Inventory.Product.Tags', name: 'Tags', caption: 'Tags', kind: 'manyToMany', entityId: 'Inventory.Tag', order: 2 }],
}
const line: EntityMeta = { ...product, id: 'Inventory.PurchaseOrderLine', name: 'PurchaseOrderLine', caption: 'Purchase Order Line', collections: [] }
const meta = { entities: [owner, line] } as unknown as MetaDocument

const entry = (changes: HistoryEntry['changes'], extra: Partial<HistoryEntry> = {}): HistoryEntry => ({
  id: 'e1',
  at: '2026-12-05T07:34:08.850990Z',
  op: 'update',
  user: { id: 'u', name: 'Admin' },
  reason: null,
  traceId: null,
  action: null,
  entityId: owner.id,
  objectId: 'o',
  changes,
  ...extra,
})

describe('history display', () => {
  it('formats member changes with meta captions, reference captions and masked values', () => {
    const references = { 'Inventory.Category': { [CAT_A]: 'Tools' } }
    const lines = historyLines(
      entry([
        { member: 'Price', old: 10, new: 12.5 },
        { member: 'CategoryId', old: CAT_B, new: CAT_A },
        { member: 'SupplierNotes', masked: true },
        { member: 'ReleasedOn', new: null },
      ]),
      owner,
      meta,
      references,
    )
    expect(lines.map((l) => l.label)).toEqual(['Price', 'Category', 'SupplierNotes', 'Released On'])
    expect(lines[0]).toMatchObject({ old: '10.00', new: '12.50' })
    // A readable target shows its caption; an unreadable one only a short id (the server sent no caption for it).
    expect(lines[1]).toMatchObject({ old: '0199a000…000b', new: 'Tools' })
    expect(lines[2]).toEqual({ key: '2:SupplierNotes', label: 'SupplierNotes', masked: true })
    expect(lines[3]).toEqual({ key: '3:ReleasedOn', label: 'Released On', new: '(empty)' })
  })

  it('shows link targets by caption and names aggregated parts', () => {
    const lines = historyLines(entry([{ collection: 'Tags', ids: [TAG] }], { op: 'link' }), owner, meta, { 'Inventory.Tag': { [TAG]: 'Eco' } })
    expect(lines).toEqual([{ key: '0:Tags', label: 'Tags', targets: ['Eco'] }])
    expect(opLabel.link).toBe('Linked')
    const part = entry([{ member: 'Price', new: 3 }], { op: 'create', entityId: line.id })
    expect(partCaption(part, owner, meta)).toBe('Purchase Order Line')
    expect(partCaption(entry([]), owner, meta)).toBeNull()
  })

  it('merges pages and their references', () => {
    const page = (id: string, refs: HistoryPage['references'], next: string | null): HistoryPage => ({ entries: [entry([], { id })], references: refs, next })
    const merged = mergePages([page('a', { C: { x: 'X' } }, 'n1'), page('b', { C: { y: 'Y' }, T: { z: null } }, null)])
    expect(merged.entries.map((e) => e.id)).toEqual(['a', 'b'])
    expect(merged.references).toEqual({ C: { x: 'X', y: 'Y' }, T: { z: null } })
  })

  it('registers the History panel by default', () => {
    expect(createDefaultRegistry().panelFor('history')).toBe(HistoryPanel)
    expect(createDefaultRegistry().panelFor('nope')).toBeUndefined()
  })

  it('requests history pages with take and the before cursor', async () => {
    const urls: string[] = []
    const fetch = (async (url: string) => {
      urls.push(url)
      return new Response(JSON.stringify({ entries: [], references: {}, next: null }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }) as unknown as typeof globalThis.fetch
    const client = new KeelClient({ baseUrl: 'http://api/', fetch })
    await client.history('Inventory.Product', 'a/b', { take: 20, before: 'cur+/=' })
    await client.history('Inventory.Product', '1')
    expect(urls).toEqual([
      'http://api/data/Inventory.Product/a%2Fb/history?take=20&before=cur%2B%2F%3D',
      'http://api/data/Inventory.Product/1/history?take=50',
    ])
  })

  it('reads file names from Content-Disposition', () => {
    expect(fileNameOf(`attachment; filename="Product_x.csv"; filename*=UTF-8''%C3%9Cr%C3%BCn.csv`)).toBe('Ürün.csv')
    expect(fileNameOf('attachment; filename="Product.xlsx"')).toBe('Product.xlsx')
    expect(fileNameOf(null)).toBeNull()
  })
})
