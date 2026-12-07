// Criteria AST, sort and aggregate specs of the Keel HTTP API (wire format; see Keel.Runtime CriteriaJson).

export type Scalar = string | number | boolean | null
export type CriteriaVariable = 'currentUserId' | 'currentTenantId' | 'now' | 'today'
export type Operand = Scalar | { var: CriteriaVariable }
export type CompareOperator = 'eq' | 'ne' | 'lt' | 'le' | 'gt' | 'ge' | 'contains' | 'startsWith' | 'endsWith'

export type Criteria =
  | { and: Criteria[] }
  | { or: Criteria[] }
  | { not: Criteria }
  | { const: boolean }
  | { field: string; op: CompareOperator; value: Scalar }
  | { field: string; op: CompareOperator; var: CriteriaVariable }
  | { field: string; op: 'in'; values: Operand[] }
  | { field: string; op: 'between'; low: Operand; high: Operand }
  | { field: string; op: 'isNull' | 'isNotNull' }
  | TreeCriteria
  | RelationCriteria
  | InSetCriteria

/** Membership in a named object set (`/api/object-sets`), evaluated with the caller's permissions; top-level AND / OR / NOT only. */
export interface InSetCriteria {
  inSet: string
}

/** Tree operators (entities with `hierarchy` meta): the anchor is an id (`value`) or every node matching `where`. */
export type TreeOperator = 'isDescendantOf' | 'isAncestorOf' | 'isChildOf'

/** `field` (optional) is a reference to a tree entity; without it the row itself is the subject. `orSelf` includes the anchor. */
export interface TreeCriteria {
  field?: string
  op: TreeOperator
  value?: string
  where?: Criteria
  orSelf?: boolean
}

/**
 * Relation criteria: objects related through the relation end `relation` (an end name from `relations` in /api/meta) to at least one
 * (`any`) or to no (`none`) readable object matching `where` (a criteria of the related entity). Related objects the caller cannot
 * read never count. `depth` 2 also follows a transitive self relation one more hop (default 1).
 */
export interface RelationCriteria {
  relation: string
  op: 'any' | 'none'
  where?: Criteria
  depth?: 2
}

export interface SortSpec {
  field: string
  desc?: boolean
}

export type AggregateFn = 'count' | 'sum' | 'min' | 'max' | 'avg'

export interface AggregateSpec {
  field: string
  fn: AggregateFn
}
