import { describe, expect, it } from 'vitest'
import { crit, criteriaFields } from '../src/api/criteria'
import { listColumns, memberByName } from '../src/model'
import {
  buildFilter,
  columnFilterCriteria,
  filterKindFor,
  groupCriteria,
  localDayStart,
  nextDay,
  rowsRequest,
  searchCriteria,
} from '../src/views/list/filterModel'
import { product, sensorReading } from './fixtures'

const columns = listColumns(product)
const col = (id: string) => columns.find((c) => c.id === id)!

describe('crit builder', () => {
  it('drops empty parts and unwraps single operands', () => {
    expect(crit.and()).toBeNull()
    expect(crit.and(null, undefined)).toBeNull()
    expect(crit.and(crit.eq('Name', 'a'), null)).toEqual({ field: 'Name', op: 'eq', value: 'a' })
  })

  it('flattens nested groups of the same kind', () => {
    const nested = crit.and(crit.and(crit.eq('A', 1), crit.eq('B', 2)), crit.eq('C', 3))
    expect(nested).toEqual({
      and: [
        { field: 'A', op: 'eq', value: 1 },
        { field: 'B', op: 'eq', value: 2 },
        { field: 'C', op: 'eq', value: 3 },
      ],
    })
    expect(crit.or(crit.and(crit.eq('A', 1), crit.eq('B', 2)), crit.eq('C', 3))).toEqual({
      or: [{ and: [{ field: 'A', op: 'eq', value: 1 }, { field: 'B', op: 'eq', value: 2 }] }, { field: 'C', op: 'eq', value: 3 }],
    })
  })

  it('refuses comparisons with null (the server requires isNull / isNotNull)', () => {
    expect(() => crit.eq('Name', null)).toThrow(/isNull/)
    expect(crit.eqOrNull('CategoryId', null)).toEqual({ field: 'CategoryId', op: 'isNull' })
  })

  it('maps an empty in-list to const false', () => {
    expect(crit.in('Status', [])).toEqual({ const: false })
    expect(crit.in('Status', [1, 2])).toEqual({ field: 'Status', op: 'in', values: [1, 2] })
  })

  it('collects referenced fields', () => {
    const c = crit.and(crit.eq('Name', 'x'), crit.not(crit.or(crit.isNull('Category.Name'), crit.gt('Price', 1))!))!
    expect([...criteriaFields(c)].sort()).toEqual(['Category.Name', 'Name', 'Price'])
  })
})

describe('list columns from meta.listView', () => {
  it('maps display paths to their reference member', () => {
    const category = col('Category.Name')
    expect(category.isReferencePath).toBe(true)
    expect(category.member.name).toBe('CategoryId')
    expect(category.caption).toBe('Category')
    expect(category.dataType).toBe('string')
  })

  it('never offers filters or grouping on json members', () => {
    expect(col('Attributes').filterable).toBe(false)
    expect(col('Attributes').groupable).toBe(false)
    expect(filterKindFor(col('Attributes'))).toBeNull()
  })

  it('chooses the filter kind by data type', () => {
    expect(filterKindFor(col('Name'))).toBe('text')
    expect(filterKindFor(col('Price'))).toBe('range')
    expect(filterKindFor(col('ReleasedOn'))).toBe('range')
    expect(filterKindFor(col('Status'))).toBe('in')
    expect(filterKindFor(col('Category.Name'))).toBe('ref')
    expect(filterKindFor(col('OwnerId'))).toBe('ref')
  })
})

describe('column filters → criteria AST', () => {
  it('string contains / startsWith / equals, trimmed; blank is no filter', () => {
    expect(columnFilterCriteria(col('Name'), { kind: 'text', op: 'contains', value: ' item ' })).toEqual({ field: 'Name', op: 'contains', value: 'item' })
    expect(columnFilterCriteria(col('Sku'), { kind: 'text', op: 'startsWith', value: 'SKU-1' })).toEqual({ field: 'Sku', op: 'startsWith', value: 'SKU-1' })
    expect(columnFilterCriteria(col('Name'), { kind: 'text', op: 'eq', value: '   ' })).toBeNull()
  })

  it('numeric ranges: between, open ends, typed numbers', () => {
    expect(columnFilterCriteria(col('Price'), { kind: 'range', min: 10, max: 99.5 })).toEqual({ field: 'Price', op: 'between', low: 10, high: 99.5 })
    expect(columnFilterCriteria(col('Stock'), { kind: 'range', min: 5 })).toEqual({ field: 'Stock', op: 'ge', value: 5 })
    expect(columnFilterCriteria(col('Stock'), { kind: 'range', max: '7' })).toEqual({ field: 'Stock', op: 'le', value: 7 })
    expect(columnFilterCriteria(col('Stock'), { kind: 'range', min: null, max: '' })).toBeNull()
  })

  it('date ranges stay calendar dates; dateTime ranges become local-day instants with an exclusive end', () => {
    expect(columnFilterCriteria(col('ReleasedOn'), { kind: 'range', min: '2025-01-01', max: '2025-06-30' })).toEqual({
      field: 'ReleasedOn',
      op: 'between',
      low: '2025-01-01',
      high: '2025-06-30',
    })
    expect(columnFilterCriteria(col('UpdatedAt'), { kind: 'range', min: '2026-12-01', max: '2026-12-04' })).toEqual({
      and: [
        { field: 'UpdatedAt', op: 'ge', value: localDayStart('2026-12-01') },
        { field: 'UpdatedAt', op: 'lt', value: localDayStart('2026-12-05') },
      ],
    })
    expect(nextDay('2024-02-28')).toBe('2024-02-29')
    expect(nextDay('2026-12-31')).toBe('2027-01-01')
  })

  it('enum in, boolean eq, reference by key, null checks', () => {
    expect(columnFilterCriteria(col('Status'), { kind: 'in', values: [1, 2] })).toEqual({ field: 'Status', op: 'in', values: [1, 2] })
    expect(columnFilterCriteria(col('Status'), { kind: 'in', values: [] })).toBeNull()
    const id = '051dd1a4-415b-8abe-892f-65e6f91d6600'
    // The display path column filters on the reference member (exact key), not on the display text.
    expect(columnFilterCriteria(col('Category.Name'), { kind: 'ref', id, display: 'Electronics' })).toEqual({ field: 'CategoryId', op: 'eq', value: id })
    expect(columnFilterCriteria(col('Category.Name'), { kind: 'null', isNull: true })).toEqual({ field: 'CategoryId', op: 'isNull' })
    const boolColumn = { ...col('Name'), dataType: 'boolean' as const, field: 'Active', id: 'Active' }
    expect(columnFilterCriteria(boolColumn, { kind: 'bool', value: false })).toEqual({ field: 'Active', op: 'eq', value: false })
  })

  it('global search targets the display member only when it is a readable string', () => {
    expect(searchCriteria(product, ' Garden ')).toEqual({ field: 'Name', op: 'contains', value: 'Garden' })
    expect(searchCriteria(product, '  ')).toBeNull()
    expect(searchCriteria(sensorReading, 'x')).toBeNull() // display = Timestamp (dateTime)
    const hidden = { ...product, members: product.members.map((m) => (m.name === 'Name' ? { ...m, canRead: false } : m)) }
    expect(searchCriteria(hidden, 'x')).toBeNull()
  })

  it('ANDs all column filters and the search', () => {
    const filter = buildFilter(
      product,
      columns,
      { Status: { kind: 'in', values: [1] }, Price: { kind: 'range', min: 100 }, Name: { kind: 'text', op: 'contains', value: '' } },
      'tools',
    )
    expect(filter).toEqual({
      and: [
        { field: 'Price', op: 'ge', value: 100 },
        { field: 'Status', op: 'in', values: [1] },
        { field: 'Name', op: 'contains', value: 'tools' },
      ],
    })
    expect(buildFilter(product, columns, {}, '')).toBeNull()
  })

  it('group filters: equality, or isNull for the empty group', () => {
    expect(groupCriteria('Category.Name', 'Garden')).toEqual({ field: 'Category.Name', op: 'eq', value: 'Garden' })
    expect(groupCriteria('Status', 0)).toEqual({ field: 'Status', op: 'eq', value: 0 })
    expect(groupCriteria('Category.Name', null)).toEqual({ field: 'Category.Name', op: 'isNull' })
  })
})

describe('rows request', () => {
  it('carries filter, multi-sort and take; telemetry adds the time range', () => {
    const request = rowsRequest({
      entity: product,
      filter: crit.eq('Status', 1),
      sort: [{ field: 'Price', desc: true }, { field: 'Name', desc: false }],
      take: 200,
      timeRange: { from: 'a', to: 'b' },
    })
    expect(request).toEqual({ take: 200, filter: { field: 'Status', op: 'eq', value: 1 }, sort: [{ field: 'Price', desc: true }, { field: 'Name' }] })
    const telemetry = rowsRequest({ entity: sensorReading, filter: null, sort: [], take: 50, timeRange: { from: '2026-12-03T00:00:00.000Z', to: '2026-12-04T00:00:00.000Z' } })
    expect(telemetry).toEqual({ take: 50, from: '2026-12-03T00:00:00.000Z', to: '2026-12-04T00:00:00.000Z' })
    expect(memberByName(sensorReading, 'Timestamp')?.dataType).toBe('dateTime')
  })
})
