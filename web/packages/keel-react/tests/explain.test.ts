import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buildExplainRequest,
  cellIndex,
  cellRoles,
  cellStyle,
  matrixColumns,
  parseSecuritySearch,
  requestFromCell,
} from '../src/admin/explain'
import { KeelClient } from '../src/api/client'
import type { MetaDocument, SecurityMatrix, SecurityMatrixCell } from '../src/api/types'
import { readOnlyMeta, setViewAsScope, setViewAsSession, subscribeViewAs, viewAsIdentity, viewAsSession, viewAsToken } from '../src/api/viewAs'
import { paths } from '../src/shell/paths'
import { product } from './fixtures'

const cell = (role: string, entity: string, over: Partial<SecurityMatrixCell> = {}): SecurityMatrixCell => ({
  role,
  entity,
  read: 'allow',
  write: 'criteria',
  create: 'allow',
  delete: 'none',
  navigate: 'allow',
  history: 'na',
  export: 'allow',
  memberDenies: [],
  deniedActions: [],
  ...over,
})

describe('matrix cell rendering', () => {
  it('maps every value to a color, label and strike-through', () => {
    expect(cellStyle('allow')).toEqual({ color: 'green', label: 'security.value.allow', strike: false })
    expect(cellStyle('allowExcept').color).toBe('yellow')
    expect(cellStyle('criteria').color).toBe('yellow')
    expect(cellStyle('members').color).toBe('blue')
    expect(cellStyle('deny')).toEqual({ color: 'red', label: 'security.value.deny', strike: true })
    expect(cellStyle('none')).toEqual({ color: 'gray', label: 'security.value.none', strike: true })
    expect(cellStyle('na').label).toBe('security.value.na')
  })

  it('indexes cells by entity and role, and appends the combined role set as a column', () => {
    const matrix: SecurityMatrix = {
      roles: ['Sales', 'Viewer'],
      entities: [{ id: 'Sales.Product', caption: 'Product', kind: 'entity' }],
      cells: [cell('Sales', 'Sales.Product'), cell('Viewer', 'Sales.Product', { write: 'none' })],
      combined: { roles: ['Sales', 'Viewer'], unknown: ['Ghost'], cells: [cell('Sales+Viewer', 'Sales.Product')] },
    }
    expect(matrixColumns(matrix)).toEqual([
      { role: 'Sales', combined: false },
      { role: 'Viewer', combined: false },
      { role: 'Sales+Viewer', combined: true },
    ])
    const index = cellIndex([...matrix.cells, ...matrix.combined!.cells])
    expect(index.get('Sales.Product')?.get('Viewer')?.write).toBe('none')
    expect(index.get('Sales.Product')?.get('Sales+Viewer')).toBeDefined()
    expect(matrixColumns({ ...matrix, combined: { roles: [], unknown: ['Ghost'], cells: [] } })).toHaveLength(2)
  })
})

describe('explain request building', () => {
  it('opens Explain from a matrix-cell click with the cell roles and entity (combined rows split on "+")', () => {
    expect(requestFromCell(cell('Sales', 'Sales.Product'))).toEqual({ roles: ['Sales'], entityId: 'Sales.Product', operation: 'read' })
    expect(requestFromCell(cell('Sales+Viewer', 'Sales.Customer'), 'write')).toEqual({
      roles: ['Sales', 'Viewer'],
      entityId: 'Sales.Customer',
      operation: 'write',
    })
    expect(cellRoles({ role: '' })).toEqual([])
  })

  it('leaves blank fields out, requires GUID ids and an action for execute', () => {
    const id = '0190a3b4-0000-7000-8000-000000000001'
    expect(buildExplainRequest({ roles: [], entityId: 'E', operation: 'read' })).toBeNull()
    expect(buildExplainRequest({ roles: ['Sales'], entityId: null, operation: 'read' })).toBeNull()
    expect(buildExplainRequest({ roles: ['Sales'], entityId: 'E', operation: 'read', userId: ' ', objectId: '', member: null })).toEqual({
      roles: ['Sales'],
      entityId: 'E',
      operation: 'read',
    })
    expect(buildExplainRequest({ roles: ['Sales'], entityId: 'E', operation: 'read', objectId: 'not-a-guid' })).toBeNull()
    expect(buildExplainRequest({ roles: ['Sales'], entityId: 'E', operation: 'write', objectId: ` ${id} `, member: 'Cost', actionId: 'A' })).toEqual({
      roles: ['Sales'],
      entityId: 'E',
      operation: 'write',
      objectId: id,
      member: 'Cost',
    })
    expect(buildExplainRequest({ roles: ['Sales'], entityId: 'E', operation: 'execute' })).toBeNull()
    expect(buildExplainRequest({ roles: ['Sales'], entityId: 'E', operation: 'execute', actionId: 'A' })?.actionId).toBe('A')
  })

  it('reads the "Why?" search (entity, GUID object) and links to the debugger', () => {
    const id = '0190a3b4-0000-7000-8000-000000000001'
    expect(parseSecuritySearch({ entity: 'Sales.Product', object: id })).toEqual({ entity: 'Sales.Product', object: id, tab: 'explain' })
    expect(parseSecuritySearch({ entity: 'Sales.Product', object: '1 OR 1=1' }).object).toBeUndefined()
    expect(parseSecuritySearch({})).toEqual({ entity: undefined, object: undefined, tab: undefined })
    expect(paths.security()).toBe('/_keel/security')
    expect(paths.security({ entity: 'Sales.Product', object: id })).toBe(`/_keel/security?entity=Sales.Product&object=${id}`)
  })
})

describe('view as', () => {
  const store = new Map<string, string>()
  beforeEach(() => {
    store.clear()
    vi.stubGlobal('sessionStorage', {
      getItem: (k: string) => store.get(k) ?? null,
      setItem: (k: string, v: string) => void store.set(k, v),
      removeItem: (k: string) => void store.delete(k),
    })
  })
  afterEach(() => {
    setViewAsSession(null)
    vi.unstubAllGlobals()
  })

  const session = (minutes: number) => ({
    token: 'payload.signature',
    expiresAt: new Date(Date.now() + minutes * 60_000).toISOString(),
    roles: ['Viewer', 'Sales'],
    userId: null,
  })

  it('partitions the meta cache identity by the viewed role set', () => {
    expect(viewAsIdentity('u1', null)).toBe('u1')
    expect(viewAsIdentity('u1', { roles: ['Viewer', 'Sales'] })).toBe('u1|viewAs:Sales,Viewer')
    expect(viewAsIdentity('u1', { roles: ['Sales', 'Viewer'] })).toBe(viewAsIdentity('u1', { roles: ['Viewer', 'Sales'] }))
  })

  it('keeps the session in sessionStorage, notifies subscribers and drops expired or malformed sessions', () => {
    const listener = vi.fn()
    const unsubscribe = subscribeViewAs(listener)
    setViewAsSession(session(10))
    expect(listener).toHaveBeenCalledTimes(1)
    expect(viewAsToken()).toBe('payload.signature')
    expect(viewAsSession()).toBe(viewAsSession()) // stable identity for useSyncExternalStore
    setViewAsSession(session(-1))
    expect(viewAsSession()).toBeNull()
    store.set('keel.viewAs', '{"token":1}')
    expect(viewAsToken()).toBeUndefined()
    unsubscribe()
  })

  it('binds the session to the signed-in identity (same-origin frames share sessionStorage)', () => {
    setViewAsScope('admin-1')
    setViewAsSession(session(10))
    expect(store.has('keel.viewAs:admin-1')).toBe(true)
    setViewAsScope('viewer-1')
    expect(viewAsToken()).toBeUndefined()
    setViewAsScope('admin-1')
    expect(viewAsToken()).toBe('payload.signature')
    setViewAsSession(null)
    setViewAsScope('')
  })

  it('sends X-Keel-View-As, shows a read-only meta and never persists it in the identity cache', async () => {
    const meta: MetaDocument = { roles: ['Sales'], administrative: false, navigation: [], entities: [product] }
    const requests: Headers[] = []
    const fetch = vi.fn(async (_url: string, init: RequestInit) => {
      requests.push(new Headers(init.headers))
      return new Response(JSON.stringify(meta), { status: 200, headers: { 'Content-Type': 'application/json', ETag: '"m1"' } })
    })
    const save = vi.fn()
    let token: string | undefined = 'tok'
    const client = new KeelClient({ baseUrl: '/api', fetch: fetch as never, viewAsToken: () => token, metaCache: { load: () => null, save } })
    expect(client.supportsViewAs).toBe(true)
    const viewed = await client.meta()
    expect(requests[0]!.get('X-Keel-View-As')).toBe('tok')
    expect(save).not.toHaveBeenCalled()
    const entity = viewed.entities[0]!
    expect(entity.operations).toMatchObject({ read: product.operations.read, write: false, create: false, delete: false, export: false })
    expect(entity.members.every((m) => !m.canWrite && !m.canCreate)).toBe(true)
    expect(entity.actions).toEqual([])
    token = undefined
    const own = await client.meta()
    expect(requests[1]!.has('X-Keel-View-As')).toBe(false)
    expect(own.entities[0]!.operations).toEqual(product.operations)
    expect(save).toHaveBeenCalledTimes(1)
    expect(readOnlyMeta(meta).entities[0]!.operations.navigate).toBe(product.operations.navigate)
  })
})
