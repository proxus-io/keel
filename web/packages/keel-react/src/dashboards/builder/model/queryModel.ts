// Query editing helpers of the panel editor: refs, variable conditions next to the criteria builder, unit choices.

import type { Criteria } from '../../../api/criteriaTypes'
import type { DashCriteria, WidgetQuery } from '../../model/doc'

/** A condition whose value comes from a dashboard variable ({"field","op","param"}). */
export interface ParamCondition {
  field: string
  op: string
  param: string
}

export const PARAM_OPS = ['in', 'eq', 'ne'] as const

const isParam = (c: DashCriteria): c is ParamCondition =>
  typeof c === 'object' && c !== null && 'param' in c && 'field' in c && typeof (c as ParamCondition).param === 'string'

/**
 * Splits a widget filter into the plain criteria (edited by the criteria builder) and the top-level variable conditions (edited as
 * "field op $variable" rows). Variable conditions nested in OR / NOT stay in the criteria (shown read-only by the builder).
 */
export const splitCriteria = (filter: DashCriteria | undefined): { criteria: Criteria | null; params: ParamCondition[] } => {
  if (!filter) return { criteria: null, params: [] }
  if (isParam(filter)) return { criteria: null, params: [filter] }
  if ('and' in filter && Array.isArray(filter.and)) {
    const parts = filter.and as DashCriteria[]
    const params = parts.filter(isParam)
    const rest = parts.filter((c) => !isParam(c)) as Criteria[]
    return { criteria: rest.length === 0 ? null : rest.length === 1 ? rest[0]! : { and: rest }, params }
  }
  return { criteria: filter as Criteria, params: [] }
}

/** The widget filter of criteria + variable conditions (undefined when both are empty). */
export const joinCriteria = (criteria: Criteria | null, params: readonly ParamCondition[]): DashCriteria | undefined => {
  const complete = params.filter((p) => p.field && p.op && p.param)
  const parts: DashCriteria[] = [...(criteria ? ('and' in criteria && Array.isArray(criteria.and) ? criteria.and : [criteria]) : []), ...complete]
  if (parts.length === 0) return undefined
  return parts.length === 1 ? parts[0] : { and: parts }
}

/** The next free query ref (A, B, ... Z, then A1...). */
export const nextRef = (queries: readonly WidgetQuery[]): string => {
  const used = new Set(queries.map((q) => q.ref))
  for (let i = 0; i < 26; i++) {
    const ref = String.fromCharCode(65 + i)
    if (!used.has(ref)) return ref
  }
  for (let n = 1; ; n++) if (!used.has(`A${n}`)) return `A${n}`
}

/** Entity a query reads (alarms may have none). */
export const queryEntity = (q: WidgetQuery): string | undefined => ('entity' in q ? q.entity : undefined)

/** Unit choices of the field config: common UCUM units by quantity, plus percent / currency / duration. */
export const UNIT_GROUPS: { group: string; units: string[] }[] = [
  { group: 'general', units: ['percent', '%', '1', 'currency', 'duration'] },
  { group: 'temperature', units: ['Cel', '[degF]', 'K'] },
  { group: 'pressure', units: ['bar', 'mbar', 'kPa', 'Pa', '[psi]'] },
  { group: 'flow', units: ['m3/h', 'L/min', 'L/s', 'kg/h'] },
  { group: 'power', units: ['W', 'kW', 'MW', 'kW.h', 'MW.h', 'V', 'A', 'Hz'] },
  { group: 'length', units: ['mm', 'cm', 'm', 'km', '[in_i]', '[ft_i]'] },
  { group: 'mass', units: ['g', 'kg', 't', '[lb_av]'] },
  { group: 'speed', units: ['m/s', 'km/h', '/min', '/h'] },
  { group: 'time', units: ['ms', 's', 'min', 'h', 'd'] },
  { group: 'data', units: ['By', 'kBy', 'MBy', 'GBy'] },
]

/** Ascending thresholds keep the base step (value null) first; the rest sort by value. */
export const sortThresholds = (steps: readonly { value: number | null; color: string }[]): { value: number | null; color: string }[] => {
  const base = steps.find((s) => s.value === null) ?? { value: null, color: 'green' }
  const rest = steps.filter((s): s is { value: number; color: string } => s.value !== null).sort((a, b) => a.value - b.value)
  return [base, ...rest]
}
