// Wire types of the user directory, role assignment and operator endpoints (/api/me, /api/users*, /api/tenants*).

/** Where effective roles come from (`Keel:Users:RoleSource`): the token, the database assignments, or both. */
export type RoleSourceMode = 'token' | 'database' | 'union'

/** One of the caller's roles with its origin (`both`: in the token and assigned in the database). */
export interface MeRole {
  name: string
  source: 'token' | 'database' | 'both'
  /** Defined in code (unknown names grant nothing). */
  known: boolean
  administrative: boolean
}

/** `GET /api/me`: the signed-in user as the server resolved them. */
export interface Me {
  id: string
  tenantId: string
  name: string
  email: string | null
  roleSource: RoleSourceMode
  roles: MeRole[]
  canAdminUsers: boolean
  /** Holds the operator role (tenant list). */
  operator: boolean
  viewAs: boolean
}

/** A user of the tenant's directory (`email` only for user administrators). */
export interface UserSummary {
  id: string
  name: string | null
  email: string | null
  active: boolean
  firstSeen: string
  lastSeen: string
  /** Roles assigned in the database. */
  roles: string[]
  /** Roles of the user's last seen token. */
  tokenRoles: string[]
  /** Roles in effect under the configured role source. */
  effectiveRoles: string[]
  administrative: boolean
}

/** A code-defined assignable role as seen by the caller for one user. */
export interface AssignableRole {
  name: string
  administrative: boolean
  assigned: boolean
  /** May the caller add / remove it for this user? */
  canChange: boolean
  /** Problem code explaining why not (`keel.users.*`), when `canChange` is false. */
  reason: string | null
}

/** `GET /api/users/{id}`. */
export interface UserDetail extends UserSummary {
  version: number
  self: boolean
  canEdit: boolean
  canChangeStatus: boolean
  /** Problem code explaining why the caller cannot edit this user at all. */
  editReason: string | null
  assignable: AssignableRole[]
}

export interface UsersPage {
  items: UserSummary[]
  total: number
  skip: number
  take: number
}

export type UserStatusFilter = 'active' | 'inactive' | 'all'

export interface UsersQuery {
  search?: string
  status?: UserStatusFilter
  skip?: number
  take?: number
}

/** One audited change of a user: `m` is `roles` (arrays) or `active` (booleans). */
export interface UserHistoryChange {
  m: string
  o: unknown
  n: unknown
}

export interface UserHistoryEntry {
  at: string
  userId: string
  userName: string
  op: string
  reason: string | null
  changes: UserHistoryChange[]
}

export interface UserHistoryPage {
  items: UserHistoryEntry[]
}

/** `GET /api/users/lookup`: the tenant's users by name (no email). */
export interface UserLookupItem {
  id: string
  name: string | null
  active: boolean
}

export interface UserLookupPage {
  items: UserLookupItem[]
}

/** Operator view of a tenant. */
export interface TenantItem {
  id: string
  displayName: string | null
  createdAt: string
  userCount: number
  activeUserCount: number
  suspended: boolean
}

export interface TenantsPage {
  items: TenantItem[]
  total: number
}

/** `PATCH /api/tenants/{id}`: only the given fields change. */
export interface TenantPatch {
  displayName?: string | null
  suspended?: boolean
}
