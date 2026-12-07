import { describe, expect, it } from 'vitest'
import type { Criteria } from '../src/api/types'
import { criteriaToFilter } from '../src/views/list/filterBuilder/fromCriteria'
import { compileFilter, filterFields, type FilterCondition, type FilterGroup } from '../src/views/list/filterBuilder/filterTree'
import { product } from './fixtures'

const fields = filterFields(product)
const strip = (g: FilterGroup | null): unknown =>
  g && {
    op: g.op,
    ...(g.not ? { not: true } : {}),
    children: g.children.map((c) =>
      c.kind === 'group' ? strip(c) : c.kind === 'relation' || c.kind === 'set' ? c : (({ id: _id, kind: _kind, ...rest }: FilterCondition) => rest)(c),
    ),
  }

describe('natural-language filter suggestions in the builder', () => {
  it('maps the server criteria to editable conditions', () => {
    const criteria = {
      and: [
        { field: 'Status', op: 'in', values: [1, 'Draft'] },
        { field: 'Price', op: 'gt', value: 10000 },
        { not: { field: 'Name', op: 'contains', value: 'test' } },
        { field: 'CategoryId', op: 'isNull' },
        { field: 'ReleasedOn', op: 'ge', value: '2026-11-06' },
        { field: 'UpdatedAt', op: 'lt', value: '2026-12-01' },
        { field: 'Stock', op: 'between', low: 1, high: 5 },
        { not: { or: [{ field: 'Status', op: 'in', values: [2] }, { field: 'Sku', op: 'startsWith', value: 'X' }] } },
        { not: { field: 'Status', op: 'in', values: [0] } },
      ],
    } as Criteria
    const { group, dropped } = criteriaToFilter(criteria, fields)
    expect(dropped).toBe(0)
    expect(strip(group)).toEqual({
      op: 'and',
      children: [
        { field: 'Status', op: 'in', values: [1, 0] },
        { field: 'Price', op: 'gt', value: 10000 },
        { field: 'Name', op: 'notContains', value: 'test' },
        { field: 'CategoryId', op: 'isNull' },
        { field: 'ReleasedOn', op: 'onOrAfter', value: '2026-11-06' },
        { field: 'UpdatedAt', op: 'before', value: '2026-12-01' },
        { field: 'Stock', op: 'between', value: 1, valueTo: 5 },
        {
          op: 'or',
          not: true,
          children: [
            { field: 'Status', op: 'in', values: [2] },
            { field: 'Sku', op: 'startsWith', value: 'X' },
          ],
        },
        { field: 'Status', op: 'notIn', values: [0] },
      ],
    })
    // The decoded tree compiles back to criteria (what the list then queries once the user applies it).
    expect(compileFilter(group, fields)).not.toBeNull()
  })

  it('resolves "me" for references and drops what the builder cannot show', () => {
    const me = criteriaToFilter({ field: 'CategoryId', op: 'eq', var: 'currentUserId' } as Criteria, fields, { userId: 'u-1', meLabel: 'me' })
    expect(strip(me.group)).toEqual({ op: 'and', children: [{ field: 'CategoryId', op: 'eq', value: 'u-1', display: 'me' }] })
    expect(criteriaToFilter({ field: 'CategoryId', op: 'eq', var: 'currentUserId' } as Criteria, fields).group).toBeNull()

    const mixed = criteriaToFilter(
      {
        or: [
          { field: 'Name', op: 'eq', value: 'A' },
          { field: 'Category.Name', op: 'eq', value: 'Tools' }, // reference path: not a builder field
          { field: 'OwnerId', op: 'eq', value: 'x' }, // plain id
          { collection: 'Movements', op: 'any' },
          { field: 'Name', op: 'gt', value: 'A' }, // not a text operator
        ],
      } as Criteria,
      fields,
    )
    expect(mixed.dropped).toBe(4)
    expect(strip(mixed.group)).toEqual({ op: 'or', children: [{ field: 'Name', op: 'eq', value: 'A' }] })
    expect(criteriaToFilter({ and: [] } as Criteria, fields)).toEqual({ group: null, dropped: 0 })
  })

  it('wraps a negated root group so the builder root stays a plain group', () => {
    const { group } = criteriaToFilter({ not: { and: [{ field: 'Name', op: 'eq', value: 'A' }] } } as Criteria, fields)
    expect(strip(group)).toEqual({ op: 'and', children: [{ op: 'and', not: true, children: [{ field: 'Name', op: 'eq', value: 'A' }] }] })
  })
})
