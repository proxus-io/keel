import { describe, expect, it } from 'vitest'
import type { ComponentType } from 'react'
import { createDefaultRegistry } from '../src/registry/defaults'
import { KeelRegistry, registerViewOverrides, viewIdFromPath, type OverrideModules } from '../src/registry/registry'
import { NumberEditor, StringEditor } from '../src/editors/basic'
import { LookupEditor } from '../src/editors/LookupEditor'
import { product } from './fixtures'
import { listColumns } from '../src/model'
import { EnumBadgeCell, ProgressCell, ReferenceCell } from '../src/views/list/cells'

const member = (name: string) => product.members.find((m) => m.name === name)!
const Dummy: ComponentType<never> = () => null

describe('component registry', () => {
  it('resolves editors by alias, then reference, then data type', () => {
    const registry = createDefaultRegistry()
    expect(registry.editorFor(member('Name'))).toBe(StringEditor)
    expect(registry.editorFor(member('Price'))).toBe(NumberEditor)
    expect(registry.editorFor(member('CategoryId'))).toBe(LookupEditor)
    const Sku = () => null
    registry.registerEditor({ alias: 'sku' }, Sku)
    expect(registry.editorFor({ ...member('Sku'), editorAlias: 'sku' })).toBe(Sku)
    expect(registry.editorFor({ ...member('Sku'), editorAlias: 'unknown' })).toBe(StringEditor)
  })

  it('resolves list cells by alias, then reference, then data type', () => {
    const registry = createDefaultRegistry()
    const columns = listColumns(product)
    const col = (id: string) => columns.find((c) => c.id === id)!
    expect(registry.cellFor(col('Category.Name'))).toBe(ReferenceCell)
    expect(registry.cellFor(col('Status'))).toBe(EnumBadgeCell)
    expect(registry.cellFor(col('Name'))).toBeUndefined()
    expect(registry.cellFor({ ...col('Stock'), member: { ...col('Stock').member, editorAlias: 'progress' } })).toBe(ProgressCell)
    const Stars = () => null
    registry.registerCell({ alias: 'stars' }, Stars).registerCell('decimal', Stars)
    expect(registry.cellFor({ ...col('Name'), member: { ...col('Name').member, editorAlias: 'stars' } })).toBe(Stars)
    expect(registry.cellFor(col('Price'))).toBe(Stars)
    // Cells and editors are separate maps: the alias editor stays as it was.
    expect(registry.editorFor({ ...member('Name'), editorAlias: 'stars' })).toBe(StringEditor)
  })

  it('maps override file names to view ids at build time', () => {
    expect(viewIdFromPath('./overrides/Product.DetailView.tsx')).toBe('Product.DetailView')
    expect(viewIdFromPath('./overrides/inventory/Inventory.Product.ListView.tsx')).toBe('Inventory.Product.ListView')
    expect(viewIdFromPath('./overrides/helpers.tsx')).toBeNull()
    const registry = new KeelRegistry()
    const modules: OverrideModules = {
      './overrides/Product.DetailView.tsx': { default: Dummy },
      './overrides/Inventory.Product.ListView.tsx': { default: Dummy },
      './overrides/shared/Panel.tsx': { default: Dummy },
    }
    expect(registerViewOverrides(registry, modules)).toEqual(['Inventory.Product.ListView', 'Product.DetailView'])
    expect(registry.viewFor(product, 'DetailView')).toBe(Dummy)
    expect(registry.viewFor(product, 'ListView')).toBe(Dummy)
    expect(registry.viewFor({ ...product, name: 'Other', detailView: { id: 'X.Other.DetailView', items: [] } }, 'DetailView')).toBeUndefined()
  })

  it('collects slot components globally and per entity, ordered', () => {
    const registry = new KeelRegistry()
    const A = () => null
    const B = () => null
    const C = () => null
    registry.registerSlot('listView.toolbar', B, { order: 2 }).registerSlot('listView.toolbar', A, { order: 1 })
    registry.registerSlot('listView.toolbar', C, { entityId: 'Inventory.Customer' })
    expect(registry.slotComponents('listView.toolbar', product.id)).toEqual([A, B])
    expect(registry.slotComponents('listView.toolbar', 'Inventory.Customer')).toEqual([C, A, B])
  })
})
