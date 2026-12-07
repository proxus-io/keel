import type { MessageKey } from '../i18n/messages.en'
import { shortGuid } from '../format'
import { MAX_LOOKUP_IDS } from '../api/usersApi'
import type { AssignableRole, TenantItem, TenantPatch, UserDetail, UserLookupItem } from '../api/usersTypes'

/** Problem codes of user administration (server `ProblemDetails.code`, and `reason` / `editReason` of a user detail). */
export const USER_PROBLEM_CODES = {
  self: 'keel.users.self',
  notAssignable: 'keel.users.notAssignable',
  escalation: 'keel.users.escalation',
  lastAdministrator: 'keel.users.lastAdministrator',
  roleSource: 'keel.users.roleSource',
  deactivated: 'keel.users.deactivated',
  suspended: 'keel.tenants.suspended',
} as const

const reasonKeys: Record<string, MessageKey> = {
  [USER_PROBLEM_CODES.self]: 'users.reason.self',
  [USER_PROBLEM_CODES.notAssignable]: 'users.reason.notAssignable',
  [USER_PROBLEM_CODES.escalation]: 'users.reason.escalation',
  [USER_PROBLEM_CODES.lastAdministrator]: 'users.reason.lastAdministrator',
  [USER_PROBLEM_CODES.roleSource]: 'users.reason.roleSource',
  [USER_PROBLEM_CODES.deactivated]: 'users.reason.deactivated',
  [USER_PROBLEM_CODES.suspended]: 'users.reason.suspended',
}

/** The message key explaining a `keel.users.*` / `keel.tenants.*` code (`users.reason.unknown` for anything else). */
export const reasonKey = (code: string | null | undefined): MessageKey => (code ? reasonKeys[code] : undefined) ?? 'users.reason.unknown'

/** Sorted, de-duplicated role names. */
export const sortRoles = (roles: Iterable<string>): string[] => [...new Set(roles)].sort((a, b) => (a < b ? -1 : a > b ? 1 : 0))

/** Adds or removes `role` from the selection. */
export const toggleRole = (selected: readonly string[], role: string, on: boolean): string[] =>
  sortRoles(on ? [...selected, role] : selected.filter((r) => r !== role))

/**
 * The role list to save: the selected assignable roles plus every stored role the page does not offer (e.g. a role assigned before it
 * stopped being assignable): the editor never drops what it does not show.
 */
export const rolesToSave = (detail: Pick<UserDetail, 'roles' | 'assignable'>, selected: readonly string[]): string[] => {
  const offered = new Set(detail.assignable.map((a) => a.name))
  return sortRoles([...detail.roles.filter((r) => !offered.has(r)), ...selected.filter((r) => offered.has(r))])
}

/** Roles added and removed by a selection compared with the stored database roles. */
export const roleDiff = (stored: readonly string[], next: readonly string[]): { added: string[]; removed: string[]; changed: boolean } => {
  const before = new Set(stored)
  const after = new Set(next)
  const added = sortRoles(next.filter((r) => !before.has(r)))
  const removed = sortRoles(stored.filter((r) => !after.has(r)))
  return { added, removed, changed: added.length > 0 || removed.length > 0 }
}

/** Is the checkbox of `role` editable for the caller (the page and the role must both allow it)? */
export const canToggle = (detail: Pick<UserDetail, 'canEdit'>, role: AssignableRole): boolean => detail.canEdit && role.canChange

/** Why a role's checkbox is disabled (message key), or null when it is editable. */
export const toggleReason = (detail: Pick<UserDetail, 'canEdit' | 'editReason'>, role: AssignableRole): MessageKey | null => {
  if (!detail.canEdit) return reasonKey(detail.editReason)
  return role.canChange ? null : reasonKey(role.reason)
}

/** The initial selection of the role editor: the stored assignable roles. */
export const initialSelection = (detail: Pick<UserDetail, 'assignable'>): string[] =>
  sortRoles(detail.assignable.filter((a) => a.assigned).map((a) => a.name))

/** The PATCH body of a tenant edit: only the fields that differ from the stored tenant (null when nothing changed). */
export const tenantPatch = (tenant: Pick<TenantItem, 'displayName' | 'suspended'>, draft: TenantPatch): TenantPatch | null => {
  const patch: TenantPatch = {}
  if (draft.displayName !== undefined) {
    const name = draft.displayName?.trim() || null
    if (name !== (tenant.displayName ?? null)) patch.displayName = name
  }
  if (draft.suspended !== undefined && draft.suspended !== tenant.suspended) patch.suspended = draft.suspended
  return Object.keys(patch).length > 0 ? patch : null
}

/** Display text of a user reference: the name, else a short id (unknown or invisible user). */
export const userDisplay = (id: string, item: UserLookupItem | null | undefined): string => item?.name || shortGuid(id)

/** Text of an audited user change value (`roles`: arrays, `active`: booleans). */
export const historyValue = (value: unknown, labels: { active: string; inactive: string; none: string }): string => {
  if (Array.isArray(value)) return value.length > 0 ? value.map(String).join(', ') : labels.none
  if (typeof value === 'boolean') return value ? labels.active : labels.inactive
  if (value === null || value === undefined) return labels.none
  return typeof value === 'string' ? value : JSON.stringify(value)
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** Is `value` a GUID string (only those are looked up)? */
export const isGuid = (value: unknown): value is string => typeof value === 'string' && GUID.test(value)

export interface UserBatcher {
  /** The user with `id` (null when unknown or not visible): ids requested in the same tick share one request. */
  load: (id: string) => Promise<UserLookupItem | null>
}

/**
 * Batches user lookups: ids requested before `schedule` fires are fetched together (`GET /api/users/lookup?ids=`, at most
 * {@link MAX_LOOKUP_IDS} per request). A failed request rejects the ids of that request only.
 */
export const createUserBatcher = (
  fetchIds: (ids: string[]) => Promise<UserLookupItem[]>,
  schedule: (run: () => void) => void = (run) => setTimeout(run, 0),
): UserBatcher => {
  let pending = new Map<string, { resolve: (item: UserLookupItem | null) => void; reject: (error: unknown) => void }[]>()
  let scheduled = false
  const flush = () => {
    scheduled = false
    const batch = pending
    pending = new Map()
    const ids = [...batch.keys()]
    for (let i = 0; i < ids.length; i += MAX_LOOKUP_IDS) {
      const chunk = ids.slice(i, i + MAX_LOOKUP_IDS)
      fetchIds(chunk).then(
        (items) => {
          const byId = new Map(items.map((item) => [item.id.toLowerCase(), item]))
          for (const id of chunk) for (const w of batch.get(id) ?? []) w.resolve(byId.get(id) ?? null)
        },
        (error: unknown) => {
          for (const id of chunk) for (const w of batch.get(id) ?? []) w.reject(error)
        },
      )
    }
  }
  return {
    load: (id) =>
      new Promise((resolve, reject) => {
        const key = id.toLowerCase()
        const waiting = pending.get(key)
        if (waiting) waiting.push({ resolve, reject })
        else pending.set(key, [{ resolve, reject }])
        if (!scheduled) {
          scheduled = true
          schedule(flush)
        }
      }),
  }
}
