import { describe, expect, it } from 'vitest'
import type { EntityMeta } from '../src/api/types'
import { listColumns } from '../src/model'
import { addChild, restoreFilter, storeFilter, updateNode } from '../src/views/list/filterBuilder/filterStore'
import {
  compileFilter,
  describeFilter,
  emptyGroup,
  filterFields,
  groupDepth,
  invalidConditions,
  MAX_CONDITIONS,
  operatorsFor,
  withinLimits,
  type FilterCondition,
  type FilterGroup,
} from '../src/views/list/filterBuilder/filterTree'
import { localDayStart, nextDay } from '../src/views/list/filterModel'
import { applyState, captureState } from '../src/views/list/variants'
import { product } from './fixtures'

const fields = filterFields(product)
const member = (name: string) => product.members.find((m) => m.name === name)!
let n = 0
const cond = (field: string, op: FilterCondition['op'], extra: Partial<FilterCondition> = {}): FilterCondition => ({
  kind: 'condition',
  id: `c${n++}`,
  field,
  op,
  ...extra,
})
const group = (op: 'and' | 'or', children: FilterGroup['children'], not = false): FilterGroup => ({
  kind: 'group',
  id: `g${n++}`,
  op,
  ...(not ? { not: true } : {}),
  children,
})

describe('advanced filter fields and operators', () => {
  it('offers readable, filterable, stored members; no JSON and no plain ids', () => {
    const names = fields.map((m) => m.name)
    expect(names).toContain('Name')
    expect(names).toContain('CategoryId')
    expect(names).not.toContain('Id')
    expect(names).not.toContain('Attributes')
    const hidden: EntityMeta = { ...product, members: product.members.map((m) => (m.name === 'Cost' ? { ...m, canRead: false } : m)) }
    expect(filterFields(hidden).map((m) => m.name)).not.toContain('Cost')
  })

  it('picks operators by data type; null tests only for nullable members', () => {
    expect(operatorsFor(member('Name'))).toContain('notContains')
    expect(operatorsFor(member('Name'))).not.toContain('isNull')
    expect(operatorsFor(member('Status'))).toEqual(['in', 'notIn'])
    expect(operatorsFor(member('Price'))).toContain('between')
    expect(operatorsFor(member('CategoryId'))).toEqual(['eq', 'ne', 'isNull', 'isNotNull'])
    expect(operatorsFor(member('ReleasedOn'))).toContain('onOrAfter')
  })
})

describe('compileFilter', () => {
  it('compiles nested AND / OR / NOT groups to the criteria wire format', () => {
    const tree = group('and', [
      cond('Name', 'notContains', { value: 'old' }),
      group('or', [cond('Status', 'in', { values: [0, 1] }), cond('Price', 'between', { value: 1, valueTo: 9 })], true),
      cond('Status', 'notIn', { values: [2] }),
    ])
    expect(compileFilter(tree, fields)).toEqual({
      and: [
        { not: { field: 'Name', op: 'contains', value: 'old' } },
        { not: { or: [{ field: 'Status', op: 'in', values: [0, 1] }, { field: 'Price', op: 'between', low: 1, high: 9 }] } },
        { not: { field: 'Status', op: 'in', values: [2] } },
      ],
    })
  })

  it('compiles day-granular dateTime comparisons in local time and plain date comparisons', () => {
    const day = '2026-03-10'
    expect(compileFilter(group('and', [cond('UpdatedAt', 'eq', { value: day })]), fields)).toEqual({
      and: [
        { field: 'UpdatedAt', op: 'ge', value: localDayStart(day) },
        { field: 'UpdatedAt', op: 'lt', value: localDayStart(nextDay(day)) },
      ],
    })
    expect(compileFilter(group('and', [cond('UpdatedAt', 'after', { value: day })]), fields)).toEqual({
      field: 'UpdatedAt',
      op: 'ge',
      value: localDayStart(nextDay(day)),
    })
    expect(compileFilter(group('and', [cond('ReleasedOn', 'onOrBefore', { value: day })]), fields)).toEqual({ field: 'ReleasedOn', op: 'le', value: day })
  })

  it('drops conditions on fields that are not offered and reports incomplete ones', () => {
    const missing = cond('Price', 'gt')
    const tree = group('and', [cond('Attributes', 'eq', { value: 'x' }), cond('Stock', 'gt', { value: 3 }), missing])
    expect(compileFilter(tree, fields)).toEqual({ field: 'Stock', op: 'gt', value: 3 })
    const invalid = invalidConditions(tree, fields)
    expect(invalid.has(missing.id)).toBe(true)
    expect(invalid.size).toBe(2)
    expect(compileFilter(emptyGroup(), fields)).toBeNull()
  })

  it('enforces the depth and size limits', () => {
    const deep = group('and', [group('or', [group('and', [group('or', [cond('Stock', 'isNull')])])])])
    expect(groupDepth(deep)).toBe(4)
    expect(withinLimits(deep)).toBe(false)
    const many = group('and', Array.from({ length: MAX_CONDITIONS + 1 }, () => cond('Stock', 'gt', { value: 1 })))
    expect(withinLimits(many)).toBe(false)
  })

  it('describes the tree for the chip', () => {
    const tree = group('and', [cond('Name', 'contains', { value: 'a' }), group('or', [cond('Status', 'in', { values: [1] }), cond('CategoryId', 'eq', { value: 'x', display: 'Tools' })])])
    expect(describeFilter(tree, fields)).toBe('Name contains "a" AND (Status is any of Active OR Category equals "Tools")')
  })
})

describe('editing and persistence', () => {
  it('updates, adds and removes nodes immutably', () => {
    const c = cond('Name', 'contains', { value: 'a' })
    const root = group('and', [c])
    const added = addChild(root, root.id, cond('Stock', 'gt', { value: 1 }))
    expect(added.children).toHaveLength(2)
    expect(root.children).toHaveLength(1)
    const removed = updateNode(added, c.id, () => null)
    expect(removed.children.map((x) => (x.kind === 'condition' ? x.field : ''))).toEqual(['Stock'])
  })

  it('round-trips through the flat stored form and drops what is no longer offered', () => {
    const tree = group('or', [cond('Name', 'eq', { value: 'a' }), group('and', [cond('Cost', 'gt', { value: 1 }), cond('CategoryId', 'eq', { value: 'id', display: 'Tools' })], true)])
    const stored = JSON.parse(JSON.stringify(storeFilter(tree)))
    const restored = restoreFilter(stored, fields)!
    expect(compileFilter(restored, fields)).toEqual(compileFilter(tree, fields))
    const withoutCost = fields.filter((m) => m.name !== 'Cost')
    const trimmed = restoreFilter(stored, withoutCost)!
    expect(JSON.stringify(compileFilter(trimmed, withoutCost))).not.toContain('Cost')
    expect(restoreFilter({ nodes: [{ parent: 3, group: 'and' }] }, fields)).toBeNull()
    expect(restoreFilter('junk', fields)).toBeNull()
  })

  it('is saved in and restored from view variants', () => {
    const columns = listColumns(product)
    const advanced = group('and', [cond('Stock', 'ge', { value: 5 })])
    const state = captureState({ sorting: [], visibility: {}, filters: {}, search: '', groupBy: null, advanced }, columns, null)
    expect(state.advancedFilter?.nodes).toHaveLength(2)
    const applied = applyState(JSON.parse(JSON.stringify(state)), columns, {}, fields)
    expect(compileFilter(applied.advanced ?? null, fields)).toEqual({ field: 'Stock', op: 'ge', value: 5 })
    expect(applyState({ v: 1 }, columns, {}, fields).advanced).toBeNull()
  })
})
