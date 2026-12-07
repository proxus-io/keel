import { datePeriods, periodTakesDays, type Criteria, type Operand } from '../../../api/criteriaTypes'
import type { MemberMeta } from '../../../api/types'
import { isNumeric } from '../../../model'
import {
  MAX_CONDITIONS,
  MAX_DEPTH,
  MAX_RELATION_DEPTH,
  isComplete,
  newSet,
  nodeId,
  operatorsFor,
  relationTarget,
  type FilterCondition,
  type FilterGroup,
  type FilterNode,
  type FilterOp,
  type FilterRelation,
  type FilterScope,
} from './filterTree'

/** A criteria tree turned into the advanced filter builder's model; `dropped` counts parts the builder cannot show. */
export interface DecodedFilter {
  group: FilterGroup | null
  dropped: number
}

export interface DecodeOptions {
  /** The signed-in user's id: a reference compared with `{var:"currentUserId"}` becomes this value. */
  userId?: string | null
  /** Chip text of that value (e.g. "me"). */
  meLabel?: string
  /** The filtered entity and the other entities' meta: needed to decode relation criteria (dropped without it). */
  scope?: FilterScope
  /** Chip text of an object set (`{"inSet":name}`); the name when absent. */
  setCaption?: (name: string) => string | undefined
}

/** What the predicates at one place of the tree are about. */
interface Place {
  fields: readonly MemberMeta[]
  scope: FilterScope | undefined
  relationLevel: number
}

type Leaf = { field: string; op: string; value?: unknown; var?: string; values?: Operand[]; low?: Operand; high?: Operand; period?: unknown; days?: unknown }

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v)

const DATE_OPS: Record<string, FilterOp> = { eq: 'eq', lt: 'before', le: 'onOrBefore', gt: 'after', ge: 'onOrAfter' }

const day = (v: unknown): string | null => (typeof v === 'string' && /^\d{4}-\d{2}-\d{2}/.test(v) ? v.slice(0, 10) : null)

const num = (v: unknown): number | null => {
  const n = typeof v === 'number' ? v : typeof v === 'string' && v.trim() !== '' ? Number(v) : NaN
  return Number.isFinite(n) ? n : null
}

const enumValue = (member: MemberMeta, v: unknown): number | null => {
  const values = member.enumValues ?? []
  if (typeof v === 'number') return values.some((e) => e.value === v) ? v : null
  if (typeof v !== 'string') return null
  return values.find((e) => e.name === v)?.value ?? null
}

/**
 * The inverse of `compileFilter` for the criteria the natural-language filter endpoint returns (AND / OR groups, NOT of a group, and
 * predicates on the builder's fields, relation criteria over offered relation ends with nested criteria on the related entity's fields), so
 * a suggestion opens as editable conditions. `not` of an `any` relation becomes `none` and vice versa. Day-granular operators are used for date and
 * dateTime fields (the builder compiles them in the user's time zone). Anything the builder cannot represent is dropped and counted.
 */
export const criteriaToFilter = (criteria: Criteria, fields: readonly MemberMeta[], options: DecodeOptions = {}): DecodedFilter => {
  let dropped = 0
  let conditions = 0
  const drop = (): null => {
    dropped++
    return null
  }

  const leaf = (raw: Leaf, negate: boolean, fields: readonly MemberMeta[]): FilterCondition | null => {
    const member = fields.find((m) => m.name === raw.field)
    if (!member) return drop()
    const c: FilterCondition = { kind: 'condition', id: nodeId(), field: member.name, op: 'eq' }
    const op = raw.op
    if (op === 'isNull' || op === 'isNotNull') {
      if (negate) return drop()
      c.op = op
    } else if (op === 'inPeriod') {
      // Relative periods stay tokens (a saved / suggested "this week" keeps meaning this week).
      const period = datePeriods.find((p) => p === raw.period)
      if (negate || !period) return drop()
      c.op = 'inPeriod'
      c.value = period
      if (periodTakesDays(period)) {
        if (typeof raw.days !== 'number') return drop()
        c.days = raw.days
      }
      if (!isComplete(c)) return drop()
    } else if (op === 'in') {
      const values = (raw.values ?? []).map((v) => enumValue(member, v))
      if (member.dataType !== 'enum' || values.length === 0 || values.some((v) => v === null)) return drop()
      c.op = negate ? 'notIn' : 'in'
      c.values = [...new Set(values as number[])]
    } else if (negate) {
      if (op !== 'contains' || typeof raw.value !== 'string') return drop()
      c.op = 'notContains'
      c.value = raw.value
    } else if (op === 'between') {
      const date = member.dataType === 'date' || member.dataType === 'dateTime'
      const low = date ? day(raw.low) : num(raw.low)
      const high = date ? day(raw.high) : num(raw.high)
      if (low === null || high === null) return drop()
      c.op = 'between'
      c.value = low
      c.valueTo = high
    } else if (member.reference) {
      if ((op !== 'eq' && op !== 'ne') || raw.var !== 'currentUserId' || !options.userId) return drop()
      c.op = op
      c.value = options.userId
      if (options.meLabel) c.display = options.meLabel
    } else if (member.dataType === 'date' || member.dataType === 'dateTime') {
      const mapped = DATE_OPS[op]
      const value = day(raw.value)
      if (!mapped || value === null) return drop()
      c.op = mapped
      c.value = value
    } else if (member.dataType === 'enum') {
      const value = enumValue(member, raw.value)
      if ((op !== 'eq' && op !== 'ne') || value === null) return drop()
      c.op = op === 'eq' ? 'in' : 'notIn'
      c.values = [value]
    } else if (member.dataType === 'boolean') {
      if (op !== 'eq' || typeof raw.value !== 'boolean') return drop()
      c.value = raw.value
    } else if (isNumeric(member.dataType)) {
      const value = num(raw.value)
      if (value === null) return drop()
      c.op = op as FilterOp
      c.value = value
    } else {
      if (typeof raw.value !== 'string') return drop()
      c.op = op as FilterOp
      c.value = raw.value
    }
    if (!operatorsFor(member).includes(c.op)) return drop()
    if (conditions >= MAX_CONDITIONS) return drop()
    conditions++
    return c
  }

  const relation = (raw: Record<string, unknown>, depth: number, negate: boolean, place: Place): FilterRelation | null => {
    const target = typeof raw.relation === 'string' ? relationTarget(place.scope, raw.relation) : null
    if (!target || (raw.op !== 'any' && raw.op !== 'none')) return drop()
    if (place.relationLevel >= MAX_RELATION_DEPTH || conditions >= MAX_CONDITIONS) return drop()
    if (raw.depth !== undefined && raw.depth !== 1 && (raw.depth !== 2 || !target.end.transitive)) return drop()
    const keys = Object.keys(raw).filter((k) => k !== 'relation' && k !== 'op' && k !== 'where' && k !== 'depth')
    if (keys.length > 0) return drop()
    conditions++
    let where: FilterGroup = { kind: 'group', id: nodeId(), op: 'and', children: [] }
    if (raw.where !== undefined) {
      const before = dropped
      // The nested group sits one level below the group holding this condition (a root condition is wrapped in a group first).
      const inner = node(raw.where, Math.max(depth, 2), false, { fields: target.fields, scope: target.scope, relationLevel: place.relationLevel + 1 })
      // A partly understood nested criteria would widen the condition: drop it all.
      if (!inner || dropped > before) {
        conditions--
        return dropped > before ? null : drop() // the dropped nested part is counted once
      }
      where = inner.kind === 'group' && !inner.not ? inner : { kind: 'group', id: nodeId(), op: 'and', children: [inner] }
    }
    const none = (raw.op === 'none') !== negate
    return { kind: 'relation', id: nodeId(), relation: target.end.name, op: none ? 'none' : 'any', ...(raw.depth === 2 ? { depth: 2 as const } : {}), where }
  }

  const node = (raw: unknown, depth: number, negate: boolean, place: Place): FilterNode | null => {
    if (!isObject(raw)) return drop()
    const list = Array.isArray(raw.and) ? raw.and : Array.isArray(raw.or) ? raw.or : null
    if (list) {
      if (depth > MAX_DEPTH) return drop()
      const children = list.map((c) => node(c, depth + 1, false, place)).filter((c): c is FilterNode => c !== null)
      if (children.length === 0) return null
      return { kind: 'group', id: nodeId(), op: Array.isArray(raw.and) ? 'and' : 'or', ...(negate ? { not: true } : {}), children }
    }
    if ('not' in raw) return negate ? drop() : node(raw.not, depth, true, place)
    if ('relation' in raw) return relation(raw, depth, negate, place)
    if ('inSet' in raw) {
      const name = raw.inSet
      if (typeof name !== 'string' || name.length === 0 || Object.keys(raw).length !== 1 || place.relationLevel > 0) return drop()
      if (conditions >= MAX_CONDITIONS) return drop()
      conditions++
      const set = newSet(name, options.setCaption?.(name))
      return negate ? { kind: 'group', id: nodeId(), op: 'and', not: true, children: [set] } : set
    }
    if (typeof raw.field === 'string' && typeof raw.op === 'string') return leaf(raw as Leaf, negate, place.fields)
    return drop()
  }

  const root = node(criteria, 1, false, { fields, scope: options.scope, relationLevel: 0 })
  if (!root) return { group: null, dropped }
  const group: FilterGroup = root.kind === 'group' && !root.not ? root : { kind: 'group', id: nodeId(), op: 'and', children: [root] }
  return { group, dropped }
}
