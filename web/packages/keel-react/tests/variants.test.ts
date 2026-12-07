import { describe, expect, it } from 'vitest'
import { listColumns } from '../src/model'
import { applyState, captureState } from '../src/views/list/variants'
import { product } from './fixtures'

const columns = listColumns(product)
const byId = (id: string) => columns.find((c) => c.id === id)!

describe('view variant state', () => {
  it('round-trips sort, visibility, column filters, search and groupBy', () => {
    const groupable = columns.find((c) => c.groupable)!
    const state = captureState(
      {
        sorting: [{ id: byId('Price').id, desc: true }],
        visibility: { [byId('Sku').id]: false },
        filters: { [byId('Name').id]: { kind: 'text', op: 'contains', value: 'drill' } },
        search: 'abc',
        groupBy: groupable.field,
      },
      columns,
      { field: 'Name', op: 'contains', value: 'drill' },
    )
    expect(state.v).toBe(1)
    expect(state.sort).toEqual([{ field: byId('Price').field, desc: true }])
    expect(state.columns?.find((c) => c.id === 'Sku')?.visible).toBe(false)
    const applied = applyState(JSON.parse(JSON.stringify(state)), columns, {})
    expect(applied.sorting).toEqual([{ id: 'Price', desc: true }])
    expect(applied.visibility.Sku).toBe(false)
    expect(applied.filters.Name).toEqual({ kind: 'text', op: 'contains', value: 'drill' })
    expect(applied.search).toBe('abc')
    expect(applied.groupBy).toBe(groupable.field)
  })

  it('drops unknown columns, sort fields, filters and groupBy; keeps default visibility for unmentioned columns', () => {
    const applied = applyState(
      {
        v: 1,
        sort: [{ field: 'Gone', desc: true }, { field: byId('Name').field }],
        columns: [{ id: 'Gone', visible: true }, { id: 'Name', visible: true }],
        columnFilters: { Gone: { kind: 'text', op: 'eq', value: 'x' }, Name: { bogus: 1 } },
        groupBy: 'Gone',
      },
      columns,
      { UpdatedAt: false },
    )
    expect(applied.sorting).toEqual([{ id: 'Name', desc: false }])
    expect(applied.visibility).toEqual({ UpdatedAt: false, Name: true })
    expect(applied.filters).toEqual({})
    expect(applied.groupBy).toBeNull()
    expect(applied.search).toBe('')
  })

  it('round-trips widths, order, frozen columns and totals; old variants without them still apply', () => {
    const layout = {
      sizing: { Price: 150, Name: 9999 },
      order: ['Price', 'Name'],
      pinning: { start: ['Sku'], end: ['Stock'] },
      totals: { Price: 'sum' as const, 'Category.Name': 'count' as const },
    }
    const state = captureState({ sorting: [], visibility: {}, filters: {}, search: '', groupBy: null, layout }, columns, null)
    expect(state.columns?.[0]).toEqual({ id: 'Sku', visible: true, pin: 'left' })
    expect(state.columns?.[1]).toEqual({ id: 'Price', visible: true, width: 150 })
    expect(state.columns?.find((c) => c.id === 'Name')?.width).toBe(1000)
    expect(state.columns?.at(-1)).toEqual({ id: 'Stock', visible: true, pin: 'right' })
    expect(state.totals).toEqual([
      { field: 'Price', fn: 'sum' },
      { field: 'Category.Name', fn: 'count' },
    ])
    const applied = applyState(JSON.parse(JSON.stringify(state)), columns, {}).layout!
    expect(applied.pinning).toEqual({ start: ['Sku'], end: ['Stock'] })
    expect(applied.sizing).toEqual({ Price: 150, Name: 1000 })
    expect(applied.order).toEqual(state.columns?.map((c) => c.id))
    expect(applied.totals).toEqual({ Price: 'sum', 'Category.Name': 'count' })

    const old = applyState({ v: 1, columns: [{ id: 'Name', visible: true }], totals: [{ field: 'Name', fn: 'sum' }, { field: 'Gone', fn: 'count' }] }, columns, {}).layout!
    expect(old.pinning).toEqual({ start: [], end: [] })
    expect(old.sizing).toEqual({})
    expect(old.totals).toEqual({})
    expect(applyState({ v: 1 }, columns, {}).layout?.totals).toBeUndefined()
  })
})
