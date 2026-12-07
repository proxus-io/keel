import type { CompareOperator, Criteria, DatePeriod, Operand, Scalar, TreeOperator } from './types'

/**
 * Small builder for the criteria wire format. Combinators drop empty operands and flatten nested groups of the same kind,
 * so UI code can AND optional parts together without special cases.
 */
export const crit = {
  and(...parts: Array<Criteria | null | undefined>): Criteria | null {
    return combine('and', parts)
  },
  or(...parts: Array<Criteria | null | undefined>): Criteria | null {
    return combine('or', parts)
  },
  not(part: Criteria): Criteria {
    return { not: part }
  },
  compare(field: string, op: CompareOperator, value: Scalar): Criteria {
    if (value === null) throw new Error(`Use isNull/isNotNull to compare '${field}' with null.`)
    return { field, op, value }
  },
  eq: (field: string, value: Scalar): Criteria => crit.compare(field, 'eq', value),
  ne: (field: string, value: Scalar): Criteria => crit.compare(field, 'ne', value),
  lt: (field: string, value: Scalar): Criteria => crit.compare(field, 'lt', value),
  le: (field: string, value: Scalar): Criteria => crit.compare(field, 'le', value),
  gt: (field: string, value: Scalar): Criteria => crit.compare(field, 'gt', value),
  ge: (field: string, value: Scalar): Criteria => crit.compare(field, 'ge', value),
  contains: (field: string, value: string): Criteria => crit.compare(field, 'contains', value),
  startsWith: (field: string, value: string): Criteria => crit.compare(field, 'startsWith', value),
  endsWith: (field: string, value: string): Criteria => crit.compare(field, 'endsWith', value),
  in(field: string, values: readonly Operand[]): Criteria {
    if (values.length === 0) return { const: false }
    return { field, op: 'in', values: [...values] }
  },
  between: (field: string, low: Operand, high: Operand): Criteria => ({ field, op: 'between', low, high }),
  isNull: (field: string): Criteria => ({ field, op: 'isNull' }),
  isNotNull: (field: string): Criteria => ({ field, op: 'isNotNull' }),
  /** The date / date-time member lies in a relative period (`days` for lastNDays / nextNDays), resolved by the server per request. */
  inPeriod: (field: string, period: DatePeriod, days?: number): Criteria =>
    period === 'lastNDays' || period === 'nextNDays' ? { field, op: 'inPeriod', period, days: days ?? 7 } : { field, op: 'inPeriod', period },
  /** Equality that maps null to isNull (e.g. for group keys). */
  eqOrNull: (field: string, value: Scalar): Criteria => (value === null ? crit.isNull(field) : crit.eq(field, value)),
  /** Tree entities: nodes below `node` (an id or a criteria of the tree entity); `orSelf` includes the anchor. */
  isDescendantOf: (node: string | Criteria, orSelf = false): Criteria => tree('isDescendantOf', node, orSelf),
  /** Tree entities: nodes above `node`; `orSelf` includes the anchor. */
  isAncestorOf: (node: string | Criteria, orSelf = false): Criteria => tree('isAncestorOf', node, orSelf),
  /** Tree entities: the direct children of `node`. */
  isChildOf: (node: string | Criteria): Criteria => tree('isChildOf', node, false),
  /**
   * Objects related through the relation end `relation` to any readable object matching `where` (`none`: to none of them). `depth` 2
   * also follows a transitive self relation one more hop.
   */
  related: (relation: string, where?: Criteria | null, options: { none?: boolean; depth?: 1 | 2 } = {}): Criteria => ({
    relation,
    op: options.none ? 'none' : 'any',
    ...(where ? { where } : {}),
    ...(options.depth === 2 ? { depth: 2 as const } : {}),
  }),
  /** Objects of the named object set (evaluated by the server with the caller's permissions; top-level AND / OR / NOT only). */
  inSet: (name: string): Criteria => ({ inSet: name }),
} as const

const tree = (op: TreeOperator, node: string | Criteria, orSelf: boolean): Criteria => ({
  op,
  ...(typeof node === 'string' ? { value: node } : { where: node }),
  ...(orSelf ? { orSelf: true } : {}),
})

const combine = (kind: 'and' | 'or', parts: Array<Criteria | null | undefined>): Criteria | null => {
  const flat: Criteria[] = []
  for (const part of parts) {
    if (!part) continue
    if (kind in part) flat.push(...(part as Record<typeof kind, Criteria[]>)[kind])
    else flat.push(part)
  }
  if (flat.length === 0) return null
  if (flat.length === 1) return flat[0] ?? null
  return kind === 'and' ? { and: flat } : { or: flat }
}

/** Collects the field paths a criteria tree references (e.g. to explain a filter or check permissions client-side). */
export const criteriaFields = (node: Criteria, into: Set<string> = new Set()): Set<string> => {
  if ('and' in node) node.and.forEach((c) => criteriaFields(c, into))
  else if ('or' in node) node.or.forEach((c) => criteriaFields(c, into))
  else if ('not' in node) criteriaFields(node.not, into)
  else if ('field' in node && node.field !== undefined) into.add(node.field)
  return into
}
