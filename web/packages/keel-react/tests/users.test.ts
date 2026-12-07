import { describe, expect, it } from 'vitest'
import { MAX_LOOKUP_IDS, usersQueryString, withReason } from '../src/api/usersApi'
import type { AssignableRole, UserDetail, UserLookupItem } from '../src/api/usersTypes'
import { en } from '../src/i18n/messages.en'
import { tr } from '../src/i18n/messages.tr'
import { historyLines } from '../src/views/detail/history'
import type { EntityMeta, HistoryEntry } from '../src/api/types'
import {
  canToggle,
  createUserBatcher,
  historyValue,
  initialSelection,
  isGuid,
  reasonKey,
  roleDiff,
  rolesToSave,
  toggleReason,
  toggleRole,
  tenantPatch,
  USER_PROBLEM_CODES,
  userDisplay,
} from '../src/users/users'

const id = (n: number) => `de000000-0000-4000-8000-${String(n).padStart(12, '0')}`

const role = (name: string, extra: Partial<AssignableRole> = {}): AssignableRole => ({
  name, administrative: false, assigned: false, canChange: true, reason: null, ...extra,
})

const detail = (extra: Partial<UserDetail> = {}): UserDetail => ({
  id: id(3), name: 'Cem Clerk', email: null, active: true, firstSeen: '2026-12-01T10:00:00Z', lastSeen: '2026-12-06T10:00:00Z',
  roles: ['Viewer'], tokenRoles: ['Clerk'], effectiveRoles: ['Clerk', 'Viewer'], administrative: false,
  version: 4, self: false, canEdit: true, canChangeStatus: true, editReason: null,
  assignable: [role('Viewer', { assigned: true }), role('Manager'), role('Administrator', { administrative: true, canChange: false, reason: 'keel.users.escalation' })],
  ...extra,
})

describe('role selection', () => {
  it('starts from the assigned assignable roles', () => {
    expect(initialSelection(detail())).toEqual(['Viewer'])
  })

  it('toggles roles sorted and de-duplicated', () => {
    expect(toggleRole(['Viewer'], 'Manager', true)).toEqual(['Manager', 'Viewer'])
    expect(toggleRole(['Manager', 'Viewer'], 'Manager', true)).toEqual(['Manager', 'Viewer'])
    expect(toggleRole(['Manager', 'Viewer'], 'Viewer', false)).toEqual(['Manager'])
  })

  it('keeps stored roles the page does not offer', () => {
    const d = detail({ roles: ['Legacy', 'Viewer'] })
    expect(rolesToSave(d, ['Manager'])).toEqual(['Legacy', 'Manager'])
    // A selection naming a role that is not offered is ignored.
    expect(rolesToSave(d, ['Ghost', 'Viewer'])).toEqual(['Legacy', 'Viewer'])
  })

  it('diffs stored and next roles', () => {
    expect(roleDiff(['Viewer'], ['Manager', 'Viewer'])).toEqual({ added: ['Manager'], removed: [], changed: true })
    expect(roleDiff(['A', 'B'], ['A'])).toEqual({ added: [], removed: ['B'], changed: true })
    expect(roleDiff(['A'], ['A']).changed).toBe(false)
  })

  it('disables roles the caller cannot change, with the server reason', () => {
    const d = detail()
    const admin = d.assignable[2]!
    expect(canToggle(d, d.assignable[0]!)).toBe(true)
    expect(canToggle(d, admin)).toBe(false)
    expect(toggleReason(d, admin)).toBe('users.reason.escalation')
    const self = detail({ canEdit: false, editReason: 'keel.users.self' })
    expect(canToggle(self, self.assignable[0]!)).toBe(false)
    expect(toggleReason(self, self.assignable[0]!)).toBe('users.reason.self')
  })
})

describe('reason codes', () => {
  it('maps every problem code to a translated message', () => {
    for (const code of Object.values(USER_PROBLEM_CODES)) {
      const key = reasonKey(code)
      expect(key).not.toBe('users.reason.unknown')
      expect(en[key]).toBeTruthy()
      expect(tr[key]).toBeTruthy()
    }
    expect(reasonKey('keel.something.else')).toBe('users.reason.unknown')
    expect(reasonKey(null)).toBe('users.reason.unknown')
  })
})

describe('tenant patch', () => {
  const tenant = { displayName: 'Acme', suspended: false }
  it('sends only changed fields', () => {
    expect(tenantPatch(tenant, { displayName: ' Acme ' })).toBeNull()
    expect(tenantPatch(tenant, { displayName: 'Acme Corp' })).toEqual({ displayName: 'Acme Corp' })
    expect(tenantPatch(tenant, { displayName: '  ' })).toEqual({ displayName: null })
    expect(tenantPatch(tenant, { suspended: true })).toEqual({ suspended: true })
    expect(tenantPatch(tenant, { suspended: false })).toBeNull()
    expect(tenantPatch({ displayName: null, suspended: true }, { displayName: '', suspended: false })).toEqual({ suspended: false })
  })
})

describe('request helpers', () => {
  it('builds the users query string', () => {
    expect(usersQueryString({})).toBe('')
    expect(usersQueryString({ search: ' ali ', status: 'active', skip: 0, take: 50 })).toBe('?search=ali&take=50')
    expect(usersQueryString({ status: 'all', skip: 50 })).toBe('?status=all&skip=50')
  })

  it('puts a non-empty reason into the body', () => {
    expect(withReason(undefined, '  ')).toBeUndefined()
    expect(withReason(undefined, ' Onboarding ')).toEqual({ reason: 'Onboarding' })
    expect(withReason({ roles: ['A'] }, 'Görev değişikliği')).toEqual({ roles: ['A'], reason: 'Görev değişikliği' })
    expect(withReason({ roles: ['A'] }, null)).toEqual({ roles: ['A'] })
  })
})

describe('user lookup batching', () => {
  const manual = () => {
    const queue: (() => void)[] = []
    return { schedule: (run: () => void) => void queue.push(run), flush: () => queue.splice(0).forEach((run) => run()) }
  }

  it('fetches ids of one tick in one request and resolves unknown ids to null', async () => {
    const calls: string[][] = []
    const known: Record<string, UserLookupItem> = { [id(1)]: { id: id(1), name: 'Admin', active: true } }
    const timer = manual()
    const batcher = createUserBatcher(async (ids) => (calls.push(ids), ids.flatMap((x) => (known[x] ? [known[x]] : []))), timer.schedule)
    const a = batcher.load(id(1))
    const b = batcher.load(id(2))
    const again = batcher.load(id(1).toUpperCase())
    timer.flush()
    expect(await a).toEqual(known[id(1)])
    expect(await b).toBeNull()
    expect(await again).toEqual(known[id(1)])
    expect(calls).toEqual([[id(1), id(2)]])
  })

  it('splits large batches and rejects only the failed chunk', async () => {
    const calls: number[] = []
    const timer = manual()
    const batcher = createUserBatcher(async (ids) => {
      calls.push(ids.length)
      if (calls.length === 2) throw new Error('boom')
      return ids.map((x) => ({ id: x, name: x, active: true }))
    }, timer.schedule)
    const loads = Array.from({ length: MAX_LOOKUP_IDS + 5 }, (_, i) => batcher.load(id(i + 1)))
    timer.flush()
    const results = await Promise.allSettled(loads)
    expect(calls).toEqual([MAX_LOOKUP_IDS, 5])
    expect(results.slice(0, MAX_LOOKUP_IDS).every((r) => r.status === 'fulfilled')).toBe(true)
    expect(results.slice(MAX_LOOKUP_IDS).every((r) => r.status === 'rejected')).toBe(true)
  })

  it('displays names, else a short id', () => {
    expect(userDisplay(id(1), { id: id(1), name: 'Admin', active: true })).toBe('Admin')
    expect(userDisplay(id(1), null)).toBe('de000000…0001')
    expect(userDisplay(id(1), { id: id(1), name: null, active: true })).toBe('de000000…0001')
    expect(isGuid(id(1))).toBe(true)
    expect(isGuid('x')).toBe(false)
    expect(isGuid(42)).toBe(false)
  })

  it('formats audited user changes', () => {
    const labels = { active: 'Active', inactive: 'Deactivated', none: 'None' }
    expect(historyValue(['A', 'B'], labels)).toBe('A, B')
    expect(historyValue([], labels)).toBe('None')
    expect(historyValue(false, labels)).toBe('Deactivated')
    expect(historyValue(null, labels)).toBe('None')
  })
})

describe('history of user references', () => {
  const asset = {
    id: 'Demo.Asset', name: 'Asset', module: 'Demo', caption: 'Asset', kind: 'entity', key: 'Id', display: 'Name',
    operations: { read: true, write: true, create: true, delete: true, navigate: true },
    members: [
      { id: 'Demo.Asset.ResponsibleId', name: 'ResponsibleId', dataType: 'guid', caption: 'Responsible', order: 1, required: false, nullable: true,
        filterable: true, sortable: true, groupable: true, canRead: true, canWrite: true, canCreate: true, editorAlias: 'user' },
      { id: 'Demo.Asset.Name', name: 'Name', dataType: 'string', caption: 'Name', order: 2, required: true, nullable: false,
        filterable: true, sortable: true, groupable: true, canRead: true, canWrite: true, canCreate: true },
    ],
  } as unknown as EntityMeta

  it('carries the raw user ids of [UserReference] members', () => {
    const entry = {
      id: 'h1', at: '2026-12-06T10:00:00Z', op: 'update', entityId: 'Demo.Asset', objectId: id(50), user: { id: id(1), name: 'Admin' },
      changes: [{ member: 'ResponsibleId', old: null, new: id(9) }, { member: 'Name', old: 'A', new: 'B' }],
    } as unknown as HistoryEntry
    const [responsible, name] = historyLines(entry, asset, undefined, {})
    expect(responsible!.userIds).toEqual({ old: null, new: id(9) })
    expect(name!.userIds).toBeUndefined()
  })
})
