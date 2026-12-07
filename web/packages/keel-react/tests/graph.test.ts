import { describe, expect, it } from 'vitest'
import type { GraphResult, RelationMeta } from '../src/api/graphTypes'
import type { EntityMeta } from '../src/api/types'
import { createDefaultRegistry } from '../src/registry/defaults'
import { RelationsPanel } from '../src/views/graph/RelationsPanel'
import { emptyGraph, entityColors, layoutGraph, mergeGraph, relationGroups, relationNames } from '../src/views/graph/graphModel'
import { paths } from '../src/shell/paths'
import { product } from './fixtures'

const P = 'p0000000-0000-7000-8000-000000000001'
const C = 'c0000000-0000-7000-8000-000000000001'
const T1 = 't0000000-0000-7000-8000-000000000001'
const T2 = 't0000000-0000-7000-8000-000000000002'
const P2 = 'p0000000-0000-7000-8000-000000000002'

const ends: RelationMeta[] = [
  { name: 'category', caption: 'Category', relation: 'Inventory.Product.category', direction: 'out', entityId: 'Inventory.Category', many: false },
  { name: 'tags', caption: 'Tags', relation: 'Inventory.Product.tags', direction: 'out', entityId: 'Inventory.Tag', many: true },
  { name: 'successors', caption: 'Successors', relation: 'Inventory.Product.predecessor', direction: 'in', entityId: 'Inventory.Product', many: true },
]
const owner: EntityMeta = { ...product, relations: ends }

const result: GraphResult = {
  nodes: [
    { entity: 'Inventory.Product', id: P, label: 'Pump', depth: 0 },
    { entity: 'Inventory.Category', id: C, label: 'Pumps', depth: 1 },
    { entity: 'Inventory.Tag', id: T1, label: 'green', depth: 1 },
    { entity: 'Inventory.Tag', id: T2, label: null, depth: 1 },
  ],
  edges: [
    { relation: 'Inventory.Product.category', from: P, to: C },
    { relation: 'Inventory.Product.tags', from: P, to: T1 },
    { relation: 'Inventory.Product.tags', from: P, to: T2 },
  ],
  truncated: [{ entity: 'Inventory.Product', id: P, relation: 'tags', omitted: 3 }],
  limitReached: false,
}

describe('relation groups', () => {
  it('groups neighbors by end, in meta order, with the omitted count; empty ends are left out', () => {
    const groups = relationGroups(owner, P, result)
    expect(groups.map((g) => g.end.name)).toEqual(['category', 'tags'])
    expect(groups[1]?.nodes.map((n) => n.id)).toEqual([T1, T2])
    expect(groups[1]?.omitted).toBe(3)
    expect(groups[0]?.omitted).toBe(0)
  })

  it('an edge pointing at the object is its inverse end', () => {
    const r: GraphResult = { nodes: [result.nodes[0]!, { entity: 'Inventory.Product', id: P2, label: 'Pump 2', depth: 1 }], edges: [{ relation: 'Inventory.Product.predecessor', from: P2, to: P }], truncated: [], limitReached: false }
    expect(relationGroups(owner, P, r).map((g) => [g.end.name, g.nodes.map((n) => n.id)])).toEqual([['successors', [P2]]])
  })
})

describe('graph state', () => {
  it('merges expansions: nodes keep their smallest depth, edges and truncations are deduplicated', () => {
    let g = mergeGraph(emptyGraph(), result)
    expect(g.nodes.size).toBe(4)
    const expansion: GraphResult = {
      nodes: [{ entity: 'Inventory.Category', id: C, label: 'Pumps', depth: 0 }, { entity: 'Inventory.Product', id: P2, label: 'Pump 2', depth: 1 }, { entity: 'Inventory.Product', id: P, label: 'Pump', depth: 1 }],
      edges: [{ relation: 'Inventory.Product.category', from: P2, to: C }, { relation: 'Inventory.Product.category', from: P, to: C }],
      truncated: [],
      limitReached: true,
    }
    g = mergeGraph(g, expansion, C)
    expect(g.nodes.get(P2)?.depth).toBe(2)
    expect(g.nodes.get(P)?.depth).toBe(0)
    expect(g.edges.size).toBe(4)
    expect(g.expanded.has(C)).toBe(true)
    expect(g.limitReached).toBe(true)
  })

  it('lays out columns by distance from the seed, deterministically and centered', () => {
    const g = mergeGraph(emptyGraph(), result)
    const layout = layoutGraph(g, P)
    expect(layout.find((p) => p.node.id === P)).toMatchObject({ x: 0, y: 0 })
    const column1 = layout.filter((p) => p.x > 0)
    expect(column1).toHaveLength(3)
    expect(column1.map((p) => p.y).reduce((a, b) => a + b, 0)).toBe(0)
    expect(layoutGraph(g, P)).toEqual(layout)
    expect([...entityColors(g).values()]).toEqual(['blue', 'teal', 'grape'])
  })

  it('offers every end name once, sorted', () => {
    expect(relationNames([owner, undefined, owner])).toEqual(['category', 'successors', 'tags'])
  })
})

describe('registration', () => {
  it('registers the Relations panel and the explorer path', () => {
    expect(createDefaultRegistry().panelFor('relations')).toBe(RelationsPanel)
    expect(paths.graph('Demo.Facility', 'x y')).toBe('/_keel/graph/Demo.Facility/x%20y')
  })
})
