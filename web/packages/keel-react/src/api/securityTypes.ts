// Wire types of the security tools (POST /security/explain, GET /security/matrix, POST /security/view-as): administrators only.
import type { Criteria } from './types'

export type ExplainOperation = 'read' | 'write' | 'create' | 'delete' | 'navigate' | 'execute' | 'history' | 'export'
export type CrudOperation = 'read' | 'write' | 'create' | 'delete' | 'navigate'

/** Body of POST /security/explain: the role set to explain (unknown names grant nothing), optionally for one object, member or action. */
export interface ExplainRequest {
  roles: string[]
  /** The user id the criteria variable `currentUserId` takes in the object probe (default: none). */
  userId?: string
  entityId: string
  operation: ExplainOperation
  objectId?: string
  member?: string
  /** With operation `execute` only. */
  actionId?: string
}

export interface ExplainDecision {
  result: 'allowed' | 'conditional' | 'denied'
  /** Stable reason code (administrative, typeDeny, typeAllow, typeAllowExceptObjects, objectRules, memberOnly, noGrant, appendOnly, …). */
  code: string
  /** The roles the decision comes from. */
  roles: string[]
  detail: string
}

/** Criteria serialized by the server; a constant is a plain boolean. */
export type ExplainCriteria = Criteria | boolean

export interface RoleContribution {
  role: string
  administrative: boolean
  policy: 'allowAllByDefault' | 'readOnlyAllByDefault' | 'denyAllByDefault'
  policyGrants: CrudOperation[]
  typeAllow: CrudOperation[]
  typeDeny: CrudOperation[]
  objectRules: { index: number; deny: boolean; operations: CrudOperation[]; criteria: ExplainCriteria }[]
  memberRules: { deny: boolean; operations: CrudOperation[]; members: string[] }[]
  action: { allowed: boolean; denied: boolean } | null
}

export interface ExplainResponse {
  roles: { known: string[]; unknown: string[] }
  administrative: boolean
  entity: { id: string; caption: string; kind: 'entity' | 'telemetry' }
  operation: ExplainOperation
  decision: ExplainDecision
  contributions: RoleContribution[]
  /** The merged predicate and its SQL; parameters carry their source (tenant, variable:…, constant), never values. */
  merged: { criteria: ExplainCriteria; sql: string | null; parameters: { name: string; type: string; source: string }[] } | null
  rls: { table: string; policy: string; forced: boolean; note: string } | null
  object: {
    found: boolean
    readable?: boolean
    writable?: boolean
    deletable?: boolean
    rules?: { role: string; index: number; matches: boolean }[]
    targetCriteria?: boolean | null
  } | null
  member: { name: string; readable: boolean; writable: boolean; reasons: string[] } | null
  action: {
    id: string
    caption: string
    allowed: boolean
    code: string
    requiredOperation: 'read' | 'write'
    targetCriteria: ExplainCriteria | null
  } | null
}

/** Matrix cell value: allow, allowExcept, criteria, members, deny, none or na (not applicable). */
export type MatrixValue = 'allow' | 'allowExcept' | 'criteria' | 'members' | 'deny' | 'none' | 'na'

export interface SecurityMatrixCell {
  /** The role (or the known roles joined with "+" in a combined row). */
  role: string
  entity: string
  read: MatrixValue
  write: MatrixValue
  create: MatrixValue
  delete: MatrixValue
  navigate: MatrixValue
  history: MatrixValue
  export: MatrixValue
  memberDenies: string[]
  deniedActions: string[]
}

export interface SecurityMatrix {
  roles: string[]
  entities: { id: string; caption: string; kind: 'entity' | 'telemetry' }[]
  cells: SecurityMatrixCell[]
  combined: { roles: string[]; unknown: string[]; cells: SecurityMatrixCell[] } | null
}

/** Body of POST /security/view-as (known roles only; the reason is audited). */
export interface ViewAsRequest {
  roles: string[]
  userId?: string
  userName?: string
  reason: string
}

/** A read-only view-as session: send `token` as X-Keel-View-As until `expiresAt`. */
export interface ViewAsSession {
  token: string
  expiresAt: string
  roles: string[]
  userId: string | null
}
