import type { Criteria, CriteriaVariable, EntityMeta, MemberMeta, Operand, Scalar } from './types'
import type { FormValue, FormValues } from '../schema/formValues'
import { isBusinessPeriod, type WeekStart } from './criteriaTypes'
import { currentWeekStart, localDate, periodDays, startOfLocalDay } from './periods'
import { currentTimeZone } from '../i18n/i18n'
import { compareCodePoints, foldText } from './keelText'

/** Values of criteria variables on the client (missing ones evaluate to UNKNOWN). */
export interface EvaluationContext {
  userId?: string | null
  tenantId?: string | null
  now?: Date
  /** Anchor zone of `today` and relative periods (IANA); default: the viewer zone (`currentTimeZone()`), else UTC. */
  timeZone?: string
  /** First day of the week of `thisWeek` & co.; default: meta `weekStart`, else Monday. */
  weekStart?: WeekStart
}

const anchorZone = (ctx: EvaluationContext): string => ctx.timeZone ?? currentTimeZone() ?? 'UTC'

type Value = string | number | boolean

/**
 * In-memory criteria evaluation on form values (see schema/formValues.ts), a port of Keel.Runtime CriteriaEvaluator semantics:
 * three-valued AND / OR / NOT (null = UNKNOWN), comparisons with a null value are UNKNOWN (`''` counts as null for nullable
 * string / guid / date members), `in` / `between` like the server, enums by name or number, `date` as YYYY-MM-DD, `dateTime` via
 * Date.parse, guids case-insensitively. Dotted (reference) fields, collection, tree and relation criteria and business periods (shifts, production days) are UNKNOWN
 * on the client.
 *
 * Not a security mechanism: it drives Conditional Appearance only. `contains` / `startsWith` / `endsWith` use the server's fold
 * (`foldText`, a port of KeelText.Fold); other string comparisons are case-sensitive in code point order (KeelText.Compare).
 */
export function evaluate(entity: EntityMeta, node: Criteria, values: FormValues, ctx: EvaluationContext = {}): boolean | null {
  if ('and' in node || 'or' in node) {
    const and = 'and' in node
    const operands = 'and' in node ? node.and : node.or
    let result: boolean | null = and
    for (const child of operands) {
      const v = evaluate(entity, child, values, ctx)
      if (v === !and) return !and // FALSE dominates AND, TRUE dominates OR
      if (v === null) result = null
    }
    return result
  }
  if ('not' in node) {
    const v = evaluate(entity, node.not, values, ctx)
    return v === null ? null : !v
  }
  if ('const' in node) return node.const
  if (!('field' in node) || node.field === undefined) return null // collection and relation criteria are evaluated by the server only
  if (isTreeOperator(node.op)) return null // tree criteria need the stored paths: server only
  const member = node.field.includes('.') ? undefined : entity.members.find((m) => m.name === node.field)
  if (!member) return null
  const value = normalize(member, values[member.name])
  switch (node.op) {
    case 'inPeriod': {
      if (value === null || !ctx.now || (member.dataType !== 'date' && member.dataType !== 'dateTime')) return null
      if (isBusinessPeriod(node.period)) return null // shifts and production days need the work calendar: server only
      const zone = anchorZone(ctx)
      const days = periodDays(node.period, node.days, ctx.now.getTime(), zone, ctx.weekStart ?? currentWeekStart())
      const [low, high] = member.dataType === 'date'
        ? [days.start, days.end]
        : [startOfLocalDay(days.start, zone), startOfLocalDay(days.end, zone)]
      return compare(value, low) >= 0 && compare(value, high) < 0
    }
    case 'isNull':
      return value === null
    case 'isNotNull':
      return value !== null
    case 'in': {
      if (value === null) return null
      let unknown = false
      for (const o of node.values) {
        const operand = convert(member, o, ctx)
        if (operand === null) unknown = true
        else if (compare(value, operand) === 0) return true
      }
      return unknown ? null : false
    }
    case 'between': {
      const low = convert(member, node.low, ctx)
      const high = convert(member, node.high, ctx)
      if (value === null || low === null || high === null) return null
      return compare(value, low) >= 0 && compare(value, high) <= 0
    }
    default: {
      const raw: Operand = 'var' in node ? { var: node.var as CriteriaVariable } : (node as { value: Scalar }).value
      const operand = convert(member, raw, ctx)
      if (value === null || operand === null) return null
      if (node.op === 'contains' || node.op === 'startsWith' || node.op === 'endsWith') {
        const s = foldText(String(value))
        const p = foldText(String(operand))
        return node.op === 'contains' ? s.includes(p) : node.op === 'startsWith' ? s.startsWith(p) : s.endsWith(p)
      }
      const cmp = compare(value, operand)
      switch (node.op) {
        case 'eq':
          return cmp === 0
        case 'ne':
          return cmp !== 0
        case 'lt':
          return cmp < 0
        case 'le':
          return cmp <= 0
        case 'gt':
          return cmp > 0
        default:
          return cmp >= 0
      }
    }
  }
}

/** {@link evaluate} where UNKNOWN counts as false. */
export const matches = (entity: EntityMeta, node: Criteria, values: FormValues, ctx: EvaluationContext = {}): boolean =>
  evaluate(entity, node, values, ctx) === true

const isNullableText = (m: MemberMeta) => m.dataType === 'guid' || m.dataType === 'date' || m.dataType === 'dateTime' || m.nullable

/** Form value → comparable value, null for SQL NULL. */
function normalize(member: MemberMeta, value: FormValue | undefined): Value | null {
  if (value === undefined || value === null) return null
  if (value === '' && member.dataType !== 'boolean' && (isNullableText(member) || member.dataType !== 'string')) return null
  switch (member.dataType) {
    case 'int32':
    case 'int64':
    case 'decimal':
    case 'double':
    case 'enum': {
      const n = typeof value === 'number' ? value : Number(value)
      return Number.isNaN(n) ? null : n
    }
    case 'boolean':
      return Boolean(value)
    case 'dateTime': {
      const t = Date.parse(String(value))
      return Number.isNaN(t) ? null : t
    }
    case 'date':
      return String(value).slice(0, 10)
    case 'guid':
      return String(value).toLowerCase()
    default:
      return String(value)
  }
}

/** Criteria operand → comparable value of the member's type; null when it cannot be known on the client. */
function convert(member: MemberMeta, operand: Operand, ctx: EvaluationContext): Value | null {
  if (operand === null) return null
  if (typeof operand === 'object') {
    switch (operand.var) {
      case 'currentUserId':
        return ctx.userId ? ctx.userId.toLowerCase() : null
      case 'currentTenantId':
        return ctx.tenantId ? ctx.tenantId.toLowerCase() : null
      case 'now':
      case 'today': {
        if (!ctx.now) return null
        const today = localDate(ctx.now.getTime(), anchorZone(ctx))
        if (member.dataType === 'date') return today
        return operand.var === 'now' ? ctx.now.getTime() : startOfLocalDay(today, anchorZone(ctx))
      }
      default:
        return null
    }
  }
  switch (member.dataType) {
    case 'enum': {
      if (typeof operand === 'number') return operand
      const byName = member.enumValues?.find((e) => e.name === operand)
      return byName ? byName.value : null
    }
    case 'int32':
    case 'int64':
    case 'decimal':
    case 'double': {
      const n = typeof operand === 'number' ? operand : Number(operand)
      return Number.isNaN(n) ? null : n
    }
    case 'boolean':
      return typeof operand === 'boolean' ? operand : null
    case 'dateTime': {
      const t = Date.parse(String(operand))
      return Number.isNaN(t) ? null : t
    }
    case 'date':
      return String(operand).slice(0, 10)
    case 'guid':
      return String(operand).toLowerCase()
    default:
      return String(operand)
  }
}

function compare(a: Value, b: Value): number {
  if (typeof a === 'number' && typeof b === 'number') return a < b ? -1 : a > b ? 1 : 0
  if (typeof a === 'boolean' && typeof b === 'boolean') return a === b ? 0 : a ? 1 : -1
  // Case-sensitive, like the server's ordinal (COLLATE "C") comparison; guids are lower-cased by normalize/convert.
  return Math.sign(compareCodePoints(String(a), String(b)))
}

function isTreeOperator(op: string): boolean {
  return op === 'isDescendantOf' || op === 'isAncestorOf' || op === 'isChildOf'
}
