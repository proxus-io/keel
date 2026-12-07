import { describe, expect, it } from 'vitest'
import { listColumns } from '../src/model'
import {
  allowedAggregates,
  clampWidth,
  dropColumn,
  effectiveTotals,
  emptyLayout,
  mergeOrder,
  moveColumn,
  normalizeLayout,
  orderedColumns,
  pin,
  pinOffsets,
  totalsSpecs,
  type GridLayout,
} from '../src/views/list/gridLayout'
import { product } from './fixtures'

const columns = listColumns(product)
const byId = (id: string) => columns.find((c) => c.id === id)!
const ids = (layout: GridLayout) => orderedColumns(columns, layout).map((c) => c.id)
const viewIds = columns.map((c) => c.id)

describe('grid layout', () => {
  it('clamps widths to the server range', () => {
    expect([clampWidth(5), clampWidth(120.4), clampWidth(5000)]).toEqual([40, 120, 1000])
  })

  it('merges a saved order: unknown ids dropped, new view columns keep their view position', () => {
    const saved = ['Price', 'Gone', 'Name', 'Price']
    const merged = mergeOrder(saved, columns)
    expect(merged.indexOf('Price')).toBeLessThan(merged.indexOf('Name'))
    expect(merged).toHaveLength(columns.length)
    expect(merged.indexOf('Sku')).toBe(merged.indexOf('Name') + 1) // Sku follows Name, as in the view
    expect(merged).not.toContain('Gone')
  })

  it('orders frozen columns at their side and moves columns within a side', () => {
    let layout = pin(pin(emptyLayout(), 'Stock', 'start'), 'Name', 'end')
    expect(ids(layout)[0]).toBe('Stock')
    expect(ids(layout).at(-1)).toBe('Name')
    layout = pin(layout, 'Price', 'start')
    expect(ids(layout).slice(0, 2)).toEqual(['Stock', 'Price'])
    layout = moveColumn(layout, columns, 'Price', -1)
    expect(ids(layout).slice(0, 2)).toEqual(['Price', 'Stock'])
    // the first unfrozen column cannot move into the frozen area by keyboard
    expect(moveColumn(layout, columns, 'Sku', -1).order[0]).not.toBe('Price')
    layout = pin(layout, 'Price', false)
    expect(layout.pinning.start).toEqual(['Stock'])
  })

  it('drops a dragged column before or after the target; dropping onto a frozen column freezes it', () => {
    let layout = dropColumn(emptyLayout(), columns, 'Name', 'Price') // dragged right: after the target
    expect(ids(layout).slice(0, 3)).toEqual(['Sku', 'Price', 'Name'])
    layout = dropColumn(layout, columns, 'Stock', 'Sku') // dragged left: before the target
    expect(ids(layout).slice(0, 2)).toEqual(['Stock', 'Sku'])
    layout = pin(layout, 'Status', 'start')
    layout = dropColumn(layout, columns, 'Sku', 'Status')
    expect(layout.pinning.start).toEqual(['Sku', 'Status'])
    expect(dropColumn(layout, columns, 'Sku', 'Sku')).toBe(layout)
  })

  it('computes sticky offsets per side with the edge column marked', () => {
    const widths: Record<string, number> = { a: 100, b: 50, c: 70, d: 30 }
    const offsets = pinOffsets(['a', 'b', 'c', 'd'], (id) => widths[id]!, { start: ['a', 'b'], end: ['d'] }, 36)
    expect(offsets.get('a')).toEqual({ side: 'start', offset: 36, edge: false })
    expect(offsets.get('b')).toEqual({ side: 'start', offset: 136, edge: true })
    expect(offsets.get('c')).toBeUndefined()
    expect(offsets.get('d')).toEqual({ side: 'end', offset: 0, edge: true })
  })

  it('allows aggregates by type, like the server', () => {
    expect(allowedAggregates(byId('Price'))).toEqual(['count', 'sum', 'avg', 'min', 'max'])
    expect(allowedAggregates(byId('Name'))).toEqual(['count', 'min', 'max'])
    expect(allowedAggregates(byId('Category.Name'))).toEqual(['count'])
    expect(allowedAggregates(byId('Attributes'))).toEqual(['count'])
  })

  it('uses the view summaries until the user chooses totals; drops disallowed ones', () => {
    const withSummary = columns.map((c) => (c.id === 'Price' ? { ...c, summary: 'sum' as const } : c.id === 'Name' ? { ...c, summary: 'avg' as const } : c))
    expect(effectiveTotals(withSummary, emptyLayout())).toEqual({ Price: 'sum' })
    const mine = { ...emptyLayout(), totals: { Stock: 'max' as const, Gone: 'sum' as const } }
    expect(effectiveTotals(withSummary, mine)).toEqual({ Stock: 'max' })
    expect(effectiveTotals(withSummary, { ...emptyLayout(), totals: {} })).toEqual({})
    expect(totalsSpecs(columns, { 'Category.Name': 'count', Price: 'avg' })).toEqual([
      { field: 'Price', fn: 'avg' },
      { field: 'Category.Name', fn: 'count' },
    ])
  })

  it('normalizes stored layouts defensively', () => {
    expect(normalizeLayout(null)).toEqual(emptyLayout())
    const layout = normalizeLayout({
      sizing: { Name: 5000, Sku: 'x', Price: 90 },
      order: ['Name', 1, 'Name'],
      pinning: { start: ['Name'], end: ['Name', 'Sku'] },
      totals: { Price: 'sum', Name: 'median' },
    })
    expect(layout).toEqual({ sizing: { Name: 1000, Price: 90 }, order: ['Name'], pinning: { start: ['Name'], end: ['Sku'] }, totals: { Price: 'sum' } })
    expect(viewIds.length).toBeGreaterThan(5)
  })
})
