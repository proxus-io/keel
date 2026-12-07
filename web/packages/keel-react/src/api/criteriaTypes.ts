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
  | PeriodCriteria
  | TreeCriteria
  | RelationCriteria
  | InSetCriteria

/** Relative calendar periods of `inPeriod` (resolved by the server per request in the anchor zone; saved filters keep the token). */
export type CalendarPeriod =
  | 'today' | 'yesterday' | 'tomorrow'
  | 'thisWeek' | 'lastWeek' | 'nextWeek'
  | 'thisMonth' | 'lastMonth'
  | 'thisQuarter' | 'lastQuarter'
  | 'thisYear' | 'lastYear'
  | 'lastNDays' | 'nextNDays'

/** Periods of the business calendar (shifts, production days): resolved by the server only (the client evaluator says UNKNOWN). */
export type BusinessPeriod = 'thisShift' | 'lastShift' | 'productionDay' | 'lastProductionDay'

export type DatePeriod = CalendarPeriod | BusinessPeriod

/** Every calendar period, in wire order. */
export const datePeriods: readonly CalendarPeriod[] = [
  'today', 'yesterday', 'tomorrow', 'thisWeek', 'lastWeek', 'nextWeek', 'thisMonth', 'lastMonth',
  'thisQuarter', 'lastQuarter', 'thisYear', 'lastYear', 'lastNDays', 'nextNDays',
]

/** Business-calendar periods (offered for entities with a `businessZone`). */
export const businessPeriods: readonly BusinessPeriod[] = ['thisShift', 'lastShift', 'productionDay', 'lastProductionDay']

/** Every period token a criteria may carry. */
export const allPeriods: readonly DatePeriod[] = [...datePeriods, ...businessPeriods]

/** True for shift / production-day periods (server-only). */
export const isBusinessPeriod = (period: string): period is BusinessPeriod => (businessPeriods as readonly string[]).includes(period)

/** Largest `days` of `lastNDays` / `nextNDays`. */
export const maxPeriodDays = 3660

/** True for the periods that take `days`. */
export const periodTakesDays = (period: DatePeriod): boolean => period === 'lastNDays' || period === 'nextNDays'

/** First day of the week (meta `weekStart`). */
export type WeekStart = 'mon' | 'sun' | 'sat'

/**
 * The date / date-time member lies in a relative period: the half-open range of local calendar days in the anchor zone (the viewer's
 * zone, or the request's `timeZone`). `lastNDays` = the last `days` days including today; `nextNDays` = the `days` days after today.
 */
export interface PeriodCriteria {
  field: string
  op: 'inPeriod'
  period: DatePeriod
  /** 1..3660, for `lastNDays` / `nextNDays` only. */
  days?: number
}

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
