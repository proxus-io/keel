import { describe, expect, it } from 'vitest'
import type { EntityMeta } from '../src/api/types'
import { detailMembers, findDetailView, findListView, layoutNodes, layoutOf, listColumns } from '../src/model'
import { KeelRegistry } from '../src/registry/registry'
import { product } from './fixtures'

const withViews: EntityMeta = {
  ...product,
  listView: { ...product.listView, hiddenColumns: ['UpdatedAt'], widths: { Stock: 90 }, captions: { Price: 'List price' }, sort: [{ field: 'Name' }] },
  detailView: {
    ...product.detailView,
    layout: {
      type: 'root', id: '$root', columns: 2,
      children: [
        { type: 'group', id: 'group:Identity', caption: 'Identity', columns: 2, span: 4, children: [{ type: 'item', id: 'Name', member: 'Inventory.Product.Name' }] },
        { type: 'tabs', id: 'tabs:Main', span: 4, children: [{ type: 'tab', id: 'tab:Stock', caption: 'Stock', columns: 2, children: [{ type: 'item', id: 'Stock', member: 'Inventory.Product.Stock' }] }] },
      ],
    },
  },
  views: [
    { id: 'Inventory.Product.Quick.DetailView', kind: 'detail', name: 'Quick', caption: 'Quick edit', items: ['Inventory.Product.Name'],
      layout: { type: 'root', id: '$root', columns: 2, children: [{ type: 'item', id: 'Name', member: 'Inventory.Product.Name' }] } },
  ],
}

describe('views in the client model', () => {
  it('synthesizes a flat layout for older servers (wide members span the row)', () => {
    const layout = layoutOf(product)
    expect(layout.type).toBe('root')
    expect(layout.children?.map((c) => c.id)).toEqual(product.detailView.items.map((id) => id.split('.').pop()))
    expect(layout.children?.find((c) => c.id === 'Attributes')?.span).toBe(2)
    expect(layoutOf(withViews)).toBe(withViews.detailView.layout)
    expect(layoutNodes(layoutOf(withViews)).map((n) => n.id)).toEqual(['$root', 'group:Identity', 'Name', 'tabs:Main', 'tab:Stock', 'Stock'])
  })

  it('carries widths, captions and initially hidden columns', () => {
    const cols = listColumns(withViews)
    expect(cols.find((c) => c.id === 'Stock')?.width).toBe(90)
    expect(cols.find((c) => c.id === 'UpdatedAt')?.initiallyHidden).toBe(true)
    expect(cols.find((c) => c.id === 'Price')?.caption).toBe('List price')
    expect(listColumns(product).every((c) => c.width === undefined && !c.initiallyHidden)).toBe(true)
  })

  it('finds named views and falls back to the default', () => {
    expect(findDetailView(withViews, 'Inventory.Product.Quick.DetailView').caption).toBe('Quick edit')
    expect(findDetailView(withViews, 'Nope')).toBe(withViews.detailView)
    expect(findListView(withViews, 'Inventory.Product.Quick.DetailView')).toBe(withViews.listView) // a detail view is no list view
    expect(detailMembers(withViews, findDetailView(withViews, 'Inventory.Product.Quick.DetailView')).map((m) => m.name)).toEqual(['Name'])
  })

  it('resolves overrides of named views by full id, short name or the entity default', () => {
    const registry = new KeelRegistry()
    const Default = () => null
    const Quick = () => null
    registry.registerView('Product.DetailView', Default)
    expect(registry.viewFor(withViews, 'DetailView', 'Inventory.Product.Quick.DetailView')).toBe(Default)
    registry.registerView('Product.Quick.DetailView', Quick)
    expect(registry.viewFor(withViews, 'DetailView', 'Inventory.Product.Quick.DetailView')).toBe(Quick)
    expect(registry.viewFor(withViews, 'DetailView')).toBe(Default)
  })
})
