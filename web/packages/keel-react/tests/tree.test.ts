import { describe, expect, it } from 'vitest'
import { KeelClient } from '../src/api/client'
import { crit, criteriaFields } from '../src/api/criteria'
import { evaluate } from '../src/api/evaluate'
import { treeLevelRequest, TREE_PAGE_SIZE } from '../src/api/treeHooks'
import type { Criteria } from '../src/api/types'
import { product } from './fixtures'

const NODE = '01900000-0000-7000-8000-000000000001'

describe('tree criteria', () => {
  it('builds the wire format of the tree operators', () => {
    expect(crit.isDescendantOf(NODE)).toEqual({ op: 'isDescendantOf', value: NODE })
    expect(crit.isDescendantOf(NODE, true)).toEqual({ op: 'isDescendantOf', value: NODE, orSelf: true })
    expect(crit.isAncestorOf(crit.eq('Name', 'x'), true)).toEqual({ op: 'isAncestorOf', where: { field: 'Name', op: 'eq', value: 'x' }, orSelf: true })
    expect(crit.isChildOf(NODE)).toEqual({ op: 'isChildOf', value: NODE })
  })

  it('is UNKNOWN on the client (paths are server-only) and contributes no fields', () => {
    const node: Criteria = crit.isDescendantOf(NODE)
    expect(evaluate(product, node, {})).toBeNull()
    expect(evaluate(product, { field: 'Name', op: 'isDescendantOf', value: NODE }, {})).toBeNull()
    expect(evaluate(product, crit.not(node), {})).toBeNull()
    expect([...criteriaFields(crit.and(node, crit.eq('Name', 'x'))!)]).toEqual(['Name'])
  })
})

describe('tree requests', () => {
  it('queries one level of the visible tree', () => {
    expect(treeLevelRequest(null, [])).toEqual({ tree: { parent: null }, take: TREE_PAGE_SIZE })
    expect(treeLevelRequest(NODE, [{ field: 'Name', desc: false }, { field: 'Code', desc: true }])).toEqual({
      tree: { parent: NODE },
      take: TREE_PAGE_SIZE,
      sort: [{ field: 'Name' }, { field: 'Code', desc: true }],
    })
  })

  it('calls the ancestors endpoint and passes excludeSubtree to lookups', async () => {
    const urls: string[] = []
    const fetch = (async (url: string) => {
      urls.push(url)
      return new Response(JSON.stringify({ items: [{ Id: NODE, Name: 'Site' }] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }) as unknown as typeof globalThis.fetch
    const client = new KeelClient({ baseUrl: 'http://api', fetch })
    expect(await client.ancestors('Inventory.Location', NODE)).toEqual({ items: [{ Id: NODE, Name: 'Site' }] })
    await client.lookup('Inventory.Location', 'si', 20, undefined, NODE)
    await client.lookup('Inventory.Location', null)
    expect(urls).toEqual([
      `http://api/data/Inventory.Location/${NODE}/ancestors`,
      `http://api/data/Inventory.Location/lookup?take=20&search=si&excludeSubtree=${NODE}`,
      'http://api/data/Inventory.Location/lookup?take=20',
    ])
  })
})
