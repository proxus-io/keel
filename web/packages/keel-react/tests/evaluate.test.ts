import { describe, expect, it } from 'vitest'
import { evaluate, matches } from '../src/api/evaluate'
import type { Criteria } from '../src/api/types'
import { toFormValues, type FormValues } from '../src/schema/formValues'
import { product } from './fixtures'

const values = (row: Record<string, unknown>): FormValues => toFormValues(product.members, row)
const ev = (c: Criteria, row: Record<string, unknown>, ctx = {}) => evaluate(product, c, values(row), ctx)

describe('evaluate (client criteria, CriteriaEvaluator semantics)', () => {
  it('compares numbers and strings; strings are case-sensitive except patterns', () => {
    expect(ev({ field: 'Stock', op: 'lt', value: 10 }, { Stock: 5 })).toBe(true)
    expect(ev({ field: 'Stock', op: 'lt', value: 10 }, { Stock: 10 })).toBe(false)
    expect(ev({ field: 'Price', op: 'between', low: 1, high: 9 }, { Price: 9 })).toBe(true)
    expect(ev({ field: 'Name', op: 'eq', value: 'saw' }, { Name: 'Saw' })).toBe(false)
    expect(ev({ field: 'Name', op: 'contains', value: 'AW' }, { Name: 'Saw' })).toBe(true)
    expect(ev({ field: 'Name', op: 'startsWith', value: 's' }, { Name: 'Saw' })).toBe(true)
    expect(ev({ field: 'Name', op: 'endsWith', value: 'x' }, { Name: 'Saw' })).toBe(false)
  })

  it('matches enums by name or number, and in-lists', () => {
    expect(ev({ field: 'Status', op: 'eq', value: 'Discontinued' }, { Status: 2 })).toBe(true)
    expect(ev({ field: 'Status', op: 'eq', value: 2 }, { Status: 'Discontinued' as unknown as number })).toBeNull() // wire rows hold numbers
    expect(ev({ field: 'Status', op: 'in', values: ['Draft', 1] }, { Status: 1 })).toBe(true)
    expect(ev({ field: 'Status', op: 'in', values: ['Draft'] }, { Status: 2 })).toBe(false)
  })

  it('uses three-valued logic: null comparisons are UNKNOWN, FALSE dominates AND, TRUE dominates OR', () => {
    const unknown: Criteria = { field: 'ReleasedOn', op: 'gt', value: '2026-01-01' }
    expect(ev(unknown, { ReleasedOn: null })).toBeNull()
    expect(ev({ not: unknown }, { ReleasedOn: null })).toBeNull()
    expect(ev({ and: [unknown, { const: false }] }, {})).toBe(false)
    expect(ev({ and: [unknown, { const: true }] }, {})).toBeNull()
    expect(ev({ or: [unknown, { const: true }] }, {})).toBe(true)
    expect(ev({ or: [unknown, { const: false }] }, {})).toBeNull()
    expect(matches(product, unknown, values({}))).toBe(false)
    expect(ev({ field: 'ReleasedOn', op: 'isNull' }, { ReleasedOn: '' })).toBe(true) // '' is null for nullable members
    expect(ev({ field: 'CategoryId', op: 'isNotNull' }, { CategoryId: '' })).toBe(false)
  })

  it('compares dates as YYYY-MM-DD and date-times by instant; guids case-insensitively', () => {
    expect(ev({ field: 'ReleasedOn', op: 'ge', value: '2026-03-01' }, { ReleasedOn: '2026-03-01' })).toBe(true)
    expect(ev({ field: 'UpdatedAt', op: 'lt', value: '2026-12-04T10:00:00Z' }, { UpdatedAt: '2026-12-04T11:00:00+02:00' })).toBe(true)
    expect(ev({ field: 'OwnerId', op: 'eq', value: 'AAAAAAAA-0000-4000-8000-000000000001' }, { OwnerId: 'aaaaaaaa-0000-4000-8000-000000000001' })).toBe(true)
  })

  it('resolves variables; missing ones and dotted fields are UNKNOWN', () => {
    const mine: Criteria = { field: 'OwnerId', op: 'eq', var: 'currentUserId' }
    expect(ev(mine, { OwnerId: 'u-1' }, { userId: 'U-1' })).toBe(true)
    expect(ev(mine, { OwnerId: 'u-1' }, {})).toBeNull()
    const now = new Date('2026-12-05T08:00:00Z')
    expect(ev({ field: 'ReleasedOn', op: 'lt', var: 'today' }, { ReleasedOn: '2026-12-04' }, { now })).toBe(true)
    expect(ev({ field: 'UpdatedAt', op: 'le', var: 'now' }, { UpdatedAt: '2026-12-05T07:00:00Z' }, { now })).toBe(true)
    expect(ev({ field: 'Category.Name', op: 'eq', value: 'Tools' }, {})).toBeNull()
  })
})
