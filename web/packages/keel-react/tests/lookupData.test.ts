import { describe, expect, it, vi } from 'vitest'
import { KeelClient } from '../src/api/client'
import type { EntityMeta } from '../src/api/types'
import { parameterValues } from '../src/editors/lookup/DependentLookup'
import { lookupColumns, lookupRequest, lookupSearch, parameterValue, rowLabel } from '../src/editors/lookup/lookupData'
import { product } from './fixtures'

const withLookup: EntityMeta = { ...product, lookupView: { id: 'Inventory.Product_Lookup', columns: ['Name', 'Sku', 'Category.Name', 'Price'] } }

describe('lookup data', () => {
  it('uses the lookup view columns (readable only), else the display member', () => {
    expect(lookupColumns(withLookup).map((c) => c.field)).toEqual(['Name', 'Sku', 'Category.Name', 'Price'])
    const hidden: EntityMeta = { ...withLookup, members: withLookup.members.map((m) => (m.name === 'Sku' ? { ...m, canRead: false } : m)) }
    expect(lookupColumns(hidden).map((c) => c.field)).not.toContain('Sku')
    expect(lookupColumns({ ...product, lookupView: undefined }).map((c) => c.field)).toEqual(['Name'])
  })

  it('searches the text columns, sorts by the chosen column then the key, and selects what it shows', () => {
    const columns = lookupColumns(withLookup)
    expect(lookupSearch(columns, '  ')).toBeNull()
    expect(lookupSearch(columns, 'dr')).toEqual({
      or: [
        { field: 'Name', op: 'contains', value: 'dr' },
        { field: 'Sku', op: 'contains', value: 'dr' },
        { field: 'Category.Name', op: 'contains', value: 'dr' },
      ],
    })
    const request = lookupRequest(withLookup, columns, '', { field: 'Price', desc: true }, 50)
    expect(request.sort).toEqual([{ field: 'Price', desc: true }, { field: 'Id' }])
    expect(request.select).toEqual(['Id', 'Name', 'Sku', 'Category.Name', 'Price'])
    expect(request.filter).toBeUndefined()
    expect(lookupRequest(withLookup, columns, '', null, 20).sort).toEqual([{ field: 'Name' }, { field: 'Id' }])
  })

  it('labels rows by the display member', () => {
    const columns = lookupColumns(withLookup)
    expect(rowLabel(withLookup, columns, { Id: '1', Name: 'Drill', Sku: 'D-1' })).toBe('Drill')
    expect(rowLabel(withLookup, columns, { Id: '1', Name: null, Sku: 'D-1' })).toBe('1')
  })

  it('converts form values to data source parameters', () => {
    expect(parameterValue('')).toBeNull()
    expect(parameterValue('abc')).toBe('abc')
    expect(parameterValue(3)).toBe(3)
    expect(parameterValue({})).toBeNull()
    expect(parameterValues(product.members, ['CategoryId', 'Stock', 'Nope'], ['', '7', 'x'])).toEqual({ CategoryId: null, Stock: 7, Nope: null })
  })

  it('posts candidates with the parameter values and the query', async () => {
    const fetch = vi.fn(async () => new Response(JSON.stringify({ rows: [], next: null }), { status: 200, headers: { 'Content-Type': 'application/json' } }))
    const client = new KeelClient({ baseUrl: 'http://api', fetch })
    await client.candidates('Demo.Publisher', 'CityId', { CountryId: 'c1' }, { take: 20 })
    const [url, init] = fetch.mock.calls[0] as unknown as [string, RequestInit]
    expect(url).toBe('http://api/data/Demo.Publisher/candidates/CityId')
    expect(init.method).toBe('POST')
    expect(JSON.parse(String(init.body))).toEqual({ this: { CountryId: 'c1' }, query: { take: 20 } })
  })
})
