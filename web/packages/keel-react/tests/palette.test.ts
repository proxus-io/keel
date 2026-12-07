import { describe, expect, it } from 'vitest'
import type { MetaDocument } from '../src/api/types'
import {
  appCommands,
  builtInCommands,
  MAX_RECENT,
  parseRecent,
  pushRecent,
  recentKey,
  recordOfPath,
  registerPaletteCommands,
} from '../src/shell/palette/paletteCommands'
import { product, sensorReading } from './fixtures'

const meta: MetaDocument = {
  roles: ['Clerk'],
  administrative: false,
  navigation: [{ group: 'Default', caption: 'Inventory', items: [{ entityId: product.id, caption: 'Product', kind: 'entity' }] }],
  entities: [
    product,
    { ...sensorReading, operations: { ...sensorReading.operations, create: true, navigate: true } },
    { ...product, id: 'Inventory.Secret', caption: 'Secret', operations: { ...product.operations, read: false, create: false, navigate: false } },
  ],
}

describe('command palette', () => {
  it('offers navigation, creatable entities and recent records the caller can still read', () => {
    const visited: string[] = []
    const commands = builtInCommands(
      meta,
      [
        { entityId: product.id, id: 'p1', caption: 'Bolt' },
        { entityId: 'Inventory.Secret', id: 's1', caption: 'Hidden' },
        { entityId: 'Gone.Entity', id: 'g1', caption: 'Gone' },
      ],
      (to) => visited.push(to),
    )
    expect(commands.map((c) => c.id)).toEqual([`go:${product.id}`, `new:${product.id}`, `recent:${product.id}:p1`])
    for (const c of commands) c.run()
    expect(visited).toEqual(['/Inventory.Product', '/Inventory.Product/new', '/Inventory.Product/p1'])
    expect(builtInCommands(undefined, [], () => {})).toEqual([])
  })

  it('adds the admin pages only when meta grants them', () => {
    const admin: MetaDocument = { ...meta, administrative: true, securityTools: { viewAs: true }, users: { canAdmin: true }, branding: { canEdit: true } }
    expect(builtInCommands(admin, [], () => {}).map((c) => c.id).filter((id) => id.startsWith('go:_keel'))).toEqual([
      'go:_keel.branding',
      'go:_keel.users',
      'go:_keel.security',
    ])
  })

  it('keeps a per-user MRU without duplicates and ignores malformed storage', () => {
    let list = parseRecent(null)
    for (let i = 0; i < 12; i++) list = pushRecent(list, { entityId: 'E', id: String(i), caption: `#${i}` })
    expect(list).toHaveLength(MAX_RECENT)
    expect(list[0]?.id).toBe('11')
    list = pushRecent(list, { entityId: 'E', id: '5', caption: 'again' })
    expect(list[0]).toEqual({ entityId: 'E', id: '5', caption: 'again' })
    expect(list.filter((r) => r.id === '5')).toHaveLength(1)
    expect(parseRecent('{"no":1}')).toEqual([])
    expect(parseRecent('not json')).toEqual([])
    expect(parseRecent('[{"entityId":"E","id":"1","caption":"x"},{"entityId":1}]')).toHaveLength(1)
    expect(recentKey('u1')).toBe('keel.recent:u1')
    expect(recentKey(null)).toBe('keel.recent:anonymous')
  })

  it('recognizes record paths only', () => {
    expect(recordOfPath('/Inventory.Product/abc')).toEqual({ entityId: 'Inventory.Product', id: 'abc' })
    expect(recordOfPath('/Inventory.Product/new')).toBeNull()
    expect(recordOfPath('/Inventory.Product')).toBeNull()
    expect(recordOfPath('/_keel/users/u1')).toBeNull()
    expect(recordOfPath('/_keel/settings')).toBeNull()
  })

  it('collects app commands and unregisters them', () => {
    const off = registerPaletteCommands(({ meta: m }) => (m?.administrative ? [] : [{ id: 'app:hello', label: 'Hello', run: () => {} }]))
    const broken = registerPaletteCommands(() => {
      throw new Error('boom')
    })
    expect(appCommands({ meta, navigate: () => {} }).map((c) => c.id)).toEqual(['app:hello'])
    off()
    broken()
    expect(appCommands({ meta, navigate: () => {} })).toEqual([])
  })
})
