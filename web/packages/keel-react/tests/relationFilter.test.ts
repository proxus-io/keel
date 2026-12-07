import { describe, expect, it } from 'vitest'
import { crit } from '../src/api/criteria'
import type { RelationMeta } from '../src/api/graphTypes'
import type { Criteria, EntityMeta } from '../src/api/types'
import { addChild, restoreFilter, storeFilter, updateNode } from '../src/views/list/filterBuilder/filterStore'
import { criteriaToFilter } from '../src/views/list/filterBuilder/fromCriteria'
import {
  compileFilter,
  countConditions,
  describeFilter,
  emptyGroup,
  filterFields,
  groupDepth,
  invalidConditions,
  newRelation,
  relationDepth,
  relationEnds,
  withinLimits,
  type FilterGroup,
  type FilterNode,
  type FilterRelation,
  type FilterScope,
} from '../src/views/list/filterBuilder/filterTree'
import { product } from './fixtures'

const end = (name: string, caption: string, entityId: string, extra: Partial<RelationMeta> = {}): RelationMeta => ({
  name,
  caption,
  relation: `x.${name}`,
  direction: 'out',
  entityId,
  many: true,
  ...extra,
})

// Machines (the product fixture's members) are part of a Line; machines feed machines (transitive).
const machine: EntityMeta = {
  ...product,
  relations: [
    end('partOf', 'Part of', 'Test.Line', { many: false }),
    end('feeds', 'Feeds', product.id, { transitive: true }),
    end('hidden', 'Hidden', 'Test.Unknown'),
  ],
}
const line: EntityMeta = { ...product, id: 'Test.Line', caption: 'Line', relations: [end('hasPart', 'Has part', product.id, { direction: 'in' })] }
const entityOf = (id: string) => (id === machine.id ? machine : id === line.id ? line : undefined)
const scope: FilterScope = { entity: machine, entityOf }
const fields = filterFields(machine)

const roundTrip = (criteria: Criteria) => {
  const decoded = criteriaToFilter(criteria, fields, { scope })
  expect(decoded.dropped).toBe(0)
  return compileFilter(decoded.group, fields, scope)
}

describe('related conditions', () => {
  it('offers only ends with a known target entity', () => {
    expect(relationEnds(scope).map((e) => e.name)).toEqual(['partOf', 'feeds'])
    expect(relationEnds(undefined)).toEqual([])
  })

  it('compiles to relation criteria (empty nested group: no where)', () => {
    const r = newRelation(relationEnds(scope)[0]!)
    expect(compileFilter({ ...emptyGroup(), children: [r] }, fields, scope)).toEqual({ relation: 'partOf', op: 'any' })
    expect(compileFilter({ ...emptyGroup(), children: [r] }, fields)).toBeNull() // no scope: left out
    expect(crit.related('feeds', crit.eq('Name', 'a'), { none: true, depth: 2 })).toEqual({
      relation: 'feeds',
      op: 'none',
      where: { field: 'Name', op: 'eq', value: 'a' },
      depth: 2,
    })
  })

  it('round-trips criteria with nested relations, none and depth 2', () => {
    const criteria: Criteria = {
      and: [
        { field: 'Price', op: 'gt', value: 5 },
        { relation: 'partOf', op: 'any', where: { and: [{ field: 'Name', op: 'contains', value: 'Line 1' }, { relation: 'hasPart', op: 'none' }] } },
        { relation: 'feeds', op: 'any', depth: 2, where: { field: 'Name', op: 'startsWith', value: 'W' } },
        { relation: 'feeds', op: 'none' },
      ],
    }
    expect(roundTrip(criteria)).toEqual({
      and: [
        { field: 'Price', op: 'gt', value: 5 },
        { relation: 'partOf', op: 'any', where: { and: [{ field: 'Name', op: 'contains', value: 'Line 1' }, { relation: 'hasPart', op: 'none' }] } },
        { relation: 'feeds', op: 'any', depth: 2, where: { field: 'Name', op: 'startsWith', value: 'W' } },
        { relation: 'feeds', op: 'none' },
      ],
    })
  })

  it('turns NOT any into none and drops what it cannot show', () => {
    expect(roundTrip({ not: { relation: 'partOf', op: 'any' } })).toEqual({ relation: 'partOf', op: 'none' })
    const drop = (c: Criteria) => criteriaToFilter(c, fields, { scope }).dropped
    expect(drop({ relation: 'hidden', op: 'any' })).toBe(1) // unknown target
    expect(drop({ relation: 'nope', op: 'any' })).toBe(1)
    expect(drop({ relation: 'partOf', op: 'any', depth: 2 })).toBe(1) // not transitive
    expect(drop({ relation: 'partOf', op: 'any', where: { field: 'Secret', op: 'eq', value: 1 } })).toBeGreaterThan(0)
    // relation nesting > 2
    expect(drop({ relation: 'partOf', op: 'any', where: { relation: 'hasPart', op: 'any', where: { relation: 'feeds', op: 'any' } } })).toBe(1)
    expect(criteriaToFilter({ relation: 'partOf', op: 'any' }, fields).dropped).toBe(1) // no scope
  })

  it('validates ends, depth and limits', () => {
    const bad: FilterRelation = { ...newRelation(end('nope', 'Nope', 'X')), id: 'bad' }
    const deep: FilterRelation = { ...newRelation(relationEnds(scope)[0]!), id: 'deep', depth: 2 }
    const root: FilterGroup = { ...emptyGroup(), children: [bad, deep] }
    expect([...invalidConditions(root, fields, scope)].sort()).toEqual(['bad', 'deep'])
    const nested = (level: number): FilterNode =>
      level === 0 ? { kind: 'condition', id: 'c', field: 'Name', op: 'eq', value: 'a' } : { ...newRelation(relationEnds(scope)[1]!), where: { ...emptyGroup(), children: [nested(level - 1)] } }
    const three: FilterGroup = { ...emptyGroup(), children: [nested(3)] }
    expect(relationDepth(three)).toBe(3)
    expect(withinLimits(three)).toBe(false)
    const two: FilterGroup = { ...emptyGroup(), children: [nested(2)] }
    expect(groupDepth(two)).toBe(3)
    expect(countConditions(two)).toBe(3)
    expect(withinLimits(two)).toBe(true)
    expect(invalidConditions(two, fields, scope).size).toBe(0)
  })

  it('edits nested groups and survives the stored form', () => {
    const r = newRelation(relationEnds(scope)[0]!)
    let root: FilterGroup = { ...emptyGroup(), children: [r] }
    root = addChild(root, r.where.id, { kind: 'condition', id: 'n', field: 'Name', op: 'contains', value: '1' })
    root = updateNode(root, r.id, (n) => ({ ...(n as FilterRelation), op: 'none' }))
    const compiled = compileFilter(root, fields, scope)
    expect(compiled).toEqual({ relation: 'partOf', op: 'none', where: { field: 'Name', op: 'contains', value: '1' } })
    const stored = JSON.parse(JSON.stringify(storeFilter(root)))
    expect(stored.nodes[1]).toEqual({ parent: 0, relation: 'partOf', rop: 'none' })
    expect(compileFilter(restoreFilter(stored, fields, scope), fields, scope)).toEqual(compiled)
    expect(restoreFilter(stored, fields)).toBeNull() // without a scope the related condition is dropped
    const noLine = { ...scope, entityOf: (id: string) => (id === machine.id ? machine : undefined) }
    expect(restoreFilter(stored, fields, noLine)).toBeNull()
  })

  it('describes related conditions', () => {
    const r: FilterRelation = { ...newRelation(relationEnds(scope)[0]!), op: 'any' }
    r.where.children.push({ kind: 'condition', id: 'n', field: 'Name', op: 'contains', value: '1' })
    const none: FilterRelation = { ...newRelation(relationEnds(scope)[1]!), op: 'none', depth: 2 }
    expect(describeFilter({ ...emptyGroup(), children: [r, none] }, fields, false, scope)).toBe(
      'Part of: any with (Name contains "1") AND Feeds (2 levels): none',
    )
  })
})
