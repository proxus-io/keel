import { crit } from '../../../api/criteria'
import type { RelationMeta } from '../../../api/graphTypes'
import { datePeriods, maxPeriodDays, periodTakesDays, type Criteria, type DatePeriod, type EntityMeta, type MemberMeta, type Scalar } from '../../../api/types'
import { t } from '../../../i18n/i18n'
import { isNumeric } from '../../../model'
import { localDayStart, nextDay } from '../filterModel'

/** Operators of the advanced filter (UI names; compiled to the criteria wire format by {@link compileFilter}). */
export type FilterOp =
  | 'eq'
  | 'ne'
  | 'lt'
  | 'le'
  | 'gt'
  | 'ge'
  | 'before'
  | 'onOrBefore'
  | 'after'
  | 'onOrAfter'
  | 'contains'
  | 'notContains'
  | 'startsWith'
  | 'endsWith'
  | 'between'
  | 'in'
  | 'notIn'
  | 'isNull'
  | 'isNotNull'
  /** Relative calendar period of a date / dateTime member (`value` = the period token, `days` for lastNDays / nextNDays). */
  | 'inPeriod'

export type FilterValue = string | number | boolean | null

export interface FilterCondition {
  kind: 'condition'
  id: string
  field: string
  op: FilterOp
  value?: FilterValue
  /** Upper bound of `between`. */
  valueTo?: FilterValue
  /** Values of `in` / `notIn` (enum values). */
  values?: number[]
  /** Display text of a reference value (chip text; the id is what is filtered). */
  display?: string
  /** Days of `inPeriod` lastNDays / nextNDays. */
  days?: number
}

export interface FilterGroup {
  kind: 'group'
  id: string
  op: 'and' | 'or'
  /** Negates the whole group (NOT). */
  not?: boolean
  children: FilterNode[]
}

/**
 * A related condition: objects related through the relation end `relation` (of the enclosing scope's entity) to any / none of the
 * related objects matching `where` (conditions on the related entity's fields; an empty group means "any related object").
 */
export interface FilterRelation {
  kind: 'relation'
  id: string
  relation: string
  op: 'any' | 'none'
  /** 2: also one more hop along a transitive self relation. */
  depth?: 2
  where: FilterGroup
}

/**
 * Membership in a named object set (`{"inSet":name}`): a set of the filtered entity, evaluated by the server with the caller's
 * permissions. Allowed only outside related conditions (the server's rule).
 */
export interface FilterSet {
  kind: 'set'
  id: string
  set: string
  /** The set's caption (chip text; the name is what is filtered). */
  display?: string
}

export type FilterNode = FilterCondition | FilterGroup | FilterRelation | FilterSet

/** A new "In object set" condition. */
export const newSet = (name: string, display?: string): FilterSet => ({ kind: 'set', id: nodeId(), set: name, ...(display ? { display } : {}) })

/** Nested group levels (the root counts as one) and conditions a filter may have (the server allows far more; this keeps it usable). */
export const MAX_DEPTH = 3
export const MAX_CONDITIONS = 50
/** Related conditions nested in each other (the server's limit). */
export const MAX_RELATION_DEPTH = 2

/**
 * The entity a filter (or a related condition's nested group) is about, and how to find other entities' metadata (meta.entities).
 * Without a scope related conditions are not offered and compile to nothing.
 */
export interface FilterScope {
  entity: EntityMeta
  entityOf: (id: string) => EntityMeta | undefined
}

/** A relation end of the scope's entity resolved to its target: the target's scope and filter fields. */
export interface RelationTarget {
  end: RelationMeta
  entity: EntityMeta
  fields: MemberMeta[]
  scope: FilterScope
}

/** The relation ends a related condition may use: listed in meta (traversable by the caller) with a known target entity. */
export const relationEnds = (scope: FilterScope | undefined): RelationMeta[] =>
  scope ? (scope.entity.relations ?? []).filter((r) => !!scope.entityOf(r.entityId)) : []

export const relationTarget = (scope: FilterScope | undefined, name: string): RelationTarget | null => {
  const end = scope?.entity.relations?.find((r) => r.name === name)
  const entity = end && scope ? scope.entityOf(end.entityId) : undefined
  if (!end || !entity || !scope) return null
  return { end, entity, fields: filterFields(entity), scope: { entity, entityOf: scope.entityOf } }
}

/** A new related condition over `end` ("any related object"). */
export const newRelation = (end: RelationMeta): FilterRelation => ({
  kind: 'relation',
  id: nodeId(),
  relation: end.name,
  op: 'any',
  where: emptyGroup('and'),
})

let counter = 0
export const nodeId = (): string => `f${Date.now().toString(36)}${(counter++).toString(36)}`

export const emptyGroup = (op: 'and' | 'or' = 'and'): FilterGroup => ({ kind: 'group', id: nodeId(), op, children: [] })

/** Members the advanced filter offers: readable, filterable, stored (not calculated), not JSON, not a plain (non-reference) id. */
export const filterFields = (entity: EntityMeta): MemberMeta[] =>
  entity.members.filter(
    (m) => m.canRead && m.filterable && !m.calculated && m.dataType !== 'json' && (m.dataType !== 'guid' || !!m.reference),
  )

const NULL_OPS: FilterOp[] = ['isNull', 'isNotNull']

/** Operators by data type (null tests only for nullable members). */
export const operatorsFor = (member: MemberMeta): FilterOp[] => {
  const nulls = member.nullable ? NULL_OPS : []
  if (member.reference) return ['eq', 'ne', ...nulls]
  switch (member.dataType) {
    case 'string':
      return ['contains', 'notContains', 'startsWith', 'endsWith', 'eq', 'ne', ...nulls]
    case 'date':
    case 'dateTime':
      return ['eq', 'before', 'onOrBefore', 'after', 'onOrAfter', 'between', 'inPeriod', ...nulls]
    case 'enum':
      return ['in', 'notIn', ...nulls]
    case 'boolean':
      return ['eq', ...nulls]
    default:
      return isNumeric(member.dataType) ? ['eq', 'ne', 'lt', 'le', 'gt', 'ge', 'between', ...nulls] : nulls
  }
}

/** A new condition on `member` with its first operator and a sensible empty value. */
export const newCondition = (member: MemberMeta): FilterCondition => {
  const op = operatorsFor(member)[0] ?? 'isNull'
  return { kind: 'condition', id: nodeId(), field: member.name, op, ...(member.dataType === 'boolean' ? { value: true } : {}) }
}

const blank = (v: unknown) => v === undefined || v === null || v === ''

/** Whether a condition has every value its operator needs. */
export const isComplete = (c: FilterCondition): boolean => {
  if (c.op === 'isNull' || c.op === 'isNotNull') return true
  if (c.op === 'in' || c.op === 'notIn') return (c.values?.length ?? 0) > 0
  if (c.op === 'between') return !blank(c.value) && !blank(c.valueTo)
  if (c.op === 'inPeriod') {
    const period = datePeriods.find((p) => p === c.value)
    if (!period) return false
    return !periodTakesDays(period) || (Number.isInteger(c.days) && (c.days ?? 0) >= 1 && (c.days ?? 0) <= maxPeriodDays)
  }
  return !blank(c.value)
}

/** Conditions of a tree; a related condition counts as one plus its nested conditions. */
export const countConditions = (node: FilterNode): number =>
  node.kind === 'condition' || node.kind === 'set'
    ? 1
    : node.kind === 'relation'
      ? 1 + countConditions(node.where)
      : node.children.reduce((n, c) => n + countConditions(c), 0)

/** Nested group levels of a tree (a lone root group = 1); a related condition's nested group is one more level. */
export const groupDepth = (node: FilterNode): number =>
  node.kind === 'condition' || node.kind === 'set' ? 0 : node.kind === 'relation' ? groupDepth(node.where) : 1 + Math.max(0, ...node.children.map(groupDepth))

/** Related conditions nested in each other (none = 0). */
export const relationDepth = (node: FilterNode): number =>
  node.kind === 'condition' || node.kind === 'set'
    ? 0
    : node.kind === 'relation'
      ? 1 + relationDepth(node.where)
      : Math.max(0, ...node.children.map(relationDepth))

/**
 * Ids of incomplete conditions, conditions on fields not offered and related conditions over unknown relation ends or with an
 * unsupported depth (any error blocks Apply). Nested conditions are checked against the related entity's fields.
 */
export const invalidConditions = (root: FilterGroup, fields: readonly MemberMeta[], scope?: FilterScope): Set<string> => {
  const invalid = new Set<string>()
  const walk = (n: FilterNode, f: readonly MemberMeta[], s: FilterScope | undefined, level: number) => {
    if (n.kind === 'group') n.children.forEach((c) => walk(c, f, s, level))
    else if (n.kind === 'set') {
      if (level > 0 || !n.set) invalid.add(n.id)
    } else if (n.kind === 'relation') {
      const target = relationTarget(s, n.relation)
      if (!target || level >= MAX_RELATION_DEPTH || (n.depth === 2 && !target.end.transitive)) invalid.add(n.id)
      else walk(n.where, target.fields, target.scope, level + 1)
    } else {
      const member = f.find((m) => m.name === n.field)
      if (!member || !operatorsFor(member).includes(n.op) || !isComplete(n)) invalid.add(n.id)
    }
  }
  walk(root, fields, scope, 0)
  return invalid
}

export const withinLimits = (root: FilterGroup): boolean =>
  countConditions(root) <= MAX_CONDITIONS && groupDepth(root) <= MAX_DEPTH && relationDepth(root) <= MAX_RELATION_DEPTH

const scalar = (member: MemberMeta, v: FilterValue | undefined): Scalar =>
  v === undefined || v === null ? null : isNumeric(member.dataType) || member.dataType === 'enum' ? Number(v) : typeof v === 'boolean' ? v : String(v)

/** Day-granular date / dateTime comparisons (dateTime: days in the user's time zone, `[day 00:00, next day 00:00)`). */
const dateCriteria = (member: MemberMeta, c: FilterCondition): Criteria | null => {
  const f = member.name
  const day = String(c.value)
  if (member.dataType === 'date') {
    switch (c.op) {
      case 'eq':
        return crit.eq(f, day)
      case 'before':
        return crit.lt(f, day)
      case 'onOrBefore':
        return crit.le(f, day)
      case 'after':
        return crit.gt(f, day)
      case 'onOrAfter':
        return crit.ge(f, day)
      case 'between':
        return crit.between(f, day, String(c.valueTo))
      default:
        return null
    }
  }
  const start = (d: string) => localDayStart(d)
  const end = (d: string) => localDayStart(nextDay(d))
  switch (c.op) {
    case 'eq':
      return crit.and(crit.ge(f, start(day)), crit.lt(f, end(day)))
    case 'before':
      return crit.lt(f, start(day))
    case 'onOrBefore':
      return crit.lt(f, end(day))
    case 'after':
      return crit.ge(f, end(day))
    case 'onOrAfter':
      return crit.ge(f, start(day))
    case 'between':
      return crit.and(crit.ge(f, start(day)), crit.lt(f, end(String(c.valueTo))))
    default:
      return null
  }
}

/** One condition as criteria (null when incomplete or the field is not offered). */
export const conditionCriteria = (c: FilterCondition, fields: readonly MemberMeta[]): Criteria | null => {
  const member = fields.find((m) => m.name === c.field)
  if (!member || !operatorsFor(member).includes(c.op) || !isComplete(c)) return null
  const f = member.name
  switch (c.op) {
    case 'isNull':
      return crit.isNull(f)
    case 'isNotNull':
      return crit.isNotNull(f)
    case 'in':
      return crit.in(f, c.values ?? [])
    case 'notIn':
      return crit.not(crit.in(f, c.values ?? []))
    case 'notContains':
      return crit.not(crit.contains(f, String(c.value)))
    case 'contains':
    case 'startsWith':
    case 'endsWith':
      return crit.compare(f, c.op, String(c.value))
    case 'inPeriod':
      return crit.inPeriod(f, c.value as DatePeriod, c.days)
    default:
      break
  }
  if (member.dataType === 'date' || member.dataType === 'dateTime') return dateCriteria(member, c)
  const value = scalar(member, c.value)
  if (value === null) return null
  switch (c.op) {
    case 'between': {
      const high = scalar(member, c.valueTo)
      return high === null ? null : crit.between(f, value, high)
    }
    case 'eq':
    case 'ne':
    case 'lt':
    case 'le':
    case 'gt':
    case 'ge':
      return crit.compare(f, c.op, value)
    default:
      return null
  }
}

/** A related condition as criteria (null when its relation end is not offered in `scope`). */
export const relationCriteria = (r: FilterRelation, scope: FilterScope | undefined): Criteria | null => {
  const target = relationTarget(scope, r.relation)
  if (!target) return null
  const where = compileFilter(r.where, target.fields, target.scope)
  return {
    relation: r.relation,
    op: r.op,
    ...(where ? { where } : {}),
    ...(r.depth === 2 && target.end.transitive ? { depth: 2 as const } : {}),
  }
}

/**
 * The tree as criteria (null when it has no complete condition); groups of one AND/OR kind are flattened, NOT groups wrapped. Related
 * conditions need `scope` (the filtered entity and the meta of the others); without it they are left out.
 */
export const compileFilter = (node: FilterNode | null, fields: readonly MemberMeta[], scope?: FilterScope): Criteria | null => {
  if (!node) return null
  if (node.kind === 'condition') return conditionCriteria(node, fields)
  if (node.kind === 'relation') return relationCriteria(node, scope)
  if (node.kind === 'set') return { inSet: node.set }
  const parts = node.children.map((c) => compileFilter(c, fields, scope))
  const combined = node.op === 'and' ? crit.and(...parts) : crit.or(...parts)
  return combined && node.not ? crit.not(combined) : combined
}

const quote = (v: unknown) => `"${String(v)}"`

/** The caption of a relative period, e.g. "this week", "last 30 days". */
export const periodLabel = (period: DatePeriod, days?: number): string => t(`filter.period.${period}`, { days: days ?? '' })

/** A readable one-line text of a condition (chip and summaries). */
export const describeCondition = (c: FilterCondition, fields: readonly MemberMeta[]): string => {
  const member = fields.find((m) => m.name === c.field)
  const caption = member?.caption ?? c.field
  const op = t(`filter.op.${c.op}`)
  if (c.op === 'isNull' || c.op === 'isNotNull') return `${caption} ${op}`
  if (c.op === 'inPeriod') return `${caption} ${op} ${periodLabel(c.value as DatePeriod, c.days)}`
  if (c.op === 'in' || c.op === 'notIn') {
    const names = (c.values ?? []).map((v) => member?.enumValues?.find((e) => e.value === v)?.caption ?? String(v))
    return `${caption} ${op} ${names.join(', ')}`
  }
  const text = (v: FilterValue | undefined) =>
    member?.reference ? quote(c.display ?? v) : typeof v === 'boolean' ? t(v ? 'common.yes' : 'common.no') : quote(v)
  if (c.op === 'between') return `${caption} ${op} ${text(c.value)} ${t('filter.valueTo')} ${text(c.valueTo)}`
  return `${caption} ${op} ${text(c.value)}`
}

/** A related condition as text, e.g. `Machines: any with (Name contains "1")`. */
export const describeRelation = (r: FilterRelation, scope: FilterScope | undefined): string => {
  const target = relationTarget(scope, r.relation)
  const caption = target?.end.caption ?? r.relation
  const where = target ? describeFilter(r.where, target.fields, false, target.scope) : ''
  const depth = r.depth === 2 ? ` ${t('filter.relation.depthShort')}` : ''
  const op = r.op === 'none' ? 'None' : 'Any'
  return where
    ? t(`filter.relation.summary${op}Where`, { relation: caption, where, depth })
    : t(`filter.relation.summary${op}`, { relation: caption, depth })
}

/** The whole tree as text, e.g. `Name contains "a" AND (Status is any of Open OR NOT (…))`. */
export const describeFilter = (node: FilterNode, fields: readonly MemberMeta[], nested = false, scope?: FilterScope): string => {
  if (node.kind === 'condition') return describeCondition(node, fields)
  if (node.kind === 'relation') return describeRelation(node, scope)
  if (node.kind === 'set') return t('filter.set.summary', { set: node.display ?? node.set })
  const parts = node.children.map((c) => describeFilter(c, fields, true, scope)).filter((s) => s.length > 0)
  if (parts.length === 0) return ''
  const joined = parts.join(` ${t(node.op === 'and' ? 'filter.andShort' : 'filter.orShort')} `)
  const wrapped = (nested && parts.length > 1) || node.not ? `(${joined})` : joined
  return node.not ? `${t('filter.notShort')} ${wrapped}` : wrapped
}
