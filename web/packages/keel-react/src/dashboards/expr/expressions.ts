// Expression queries of a widget: evaluated in dependency order over all query results (hidden ones included); each yields a
// QueryResult (time frame, category frame or one-row frame of scalars), forbidden / error when an operand is.

import { t } from '../../i18n/i18n'
import { localText } from '../format/fieldConfig'
import type { DashboardWidget, ExpressionQuery } from '../model/doc'
import type { DataFrame, FrameField, QueryResult } from '../model/wire'
import { checkAst, toExprError } from './check'
import { OperandFailure, evalQueryNode, operandOf, type QVal, type Vec } from './evalQuery'
import { parseCached } from './parser'
import { num } from './values'

const numbers = (values: readonly (number | string | boolean | null)[]): (number | null)[] => {
  const out = new Array<number | null>(values.length)
  for (let i = 0; i < values.length; i++) out[i] = num(values[i])
  return out
}

/** The frame of an evaluated expression (see ExpressionQuery). */
export const frameOf = (value: QVal, query: ExpressionQuery): DataFrame => {
  const name = localText(query.name) || undefined
  const unit = query.unit ? { unit: query.unit } : {}
  if (value.t === 'const') {
    return { fields: [{ name: query.ref, type: 'number', ...(name ? { caption: name } : {}), ...unit, values: [num(value.v)] }] }
  }
  if (value.vecs.length === 0) return { fields: [] }
  const kind = value.vecs[0]!.kind
  const vecs = value.vecs.filter((v) => v.kind === kind)
  const multi = vecs.length > 1
  const fieldOf = (v: Vec, values: (number | null)[]): FrameField => ({
    name: query.ref,
    type: 'number',
    ...(multi ? { caption: `${name ?? query.ref} · ${v.display}`, series: v.label } : name ? { caption: name } : {}),
    ...unit,
    values,
  })
  if (kind === 'scalar') return { fields: vecs.map((v) => fieldOf(v, [num(v.values[0] ?? null)])) }
  const first = vecs[0]!
  const shared = vecs.every((v) => v.index === first.index || (v.index.length === first.index.length && v.index.every((x, i) => x === first.index[i])))
  if (kind === 'time') {
    if (shared) return { fields: [{ name: 'time', type: 'time', values: [...first.index] }, ...vecs.map((v) => fieldOf(v, numbers(v.values)))] }
    const all = new Set<number>()
    for (const v of vecs) for (const x of v.index) if (typeof x === 'number' && Number.isFinite(x)) all.add(x)
    const x = [...all].sort((a, b) => a - b)
    const at = new Map(x.map((ms, i) => [ms, i]))
    return {
      fields: [
        { name: 'time', type: 'time', values: x },
        ...vecs.map((v) => {
          const col = new Array<number | null>(x.length).fill(null)
          v.index.forEach((ms, i) => {
            const k = at.get(ms as number)
            if (k !== undefined) col[k] = num(v.values[i] ?? null)
          })
          return fieldOf(v, col)
        }),
      ],
    }
  }
  // Category frames: the union of categories in first-seen order, one number field per vector.
  const keyField = first.keyField
  const order = new Map<string | number, number>()
  const keys: (string | number | boolean | null)[] = []
  for (const v of vecs) {
    v.index.forEach((k, i) => {
      if (order.has(k)) return
      order.set(k, keys.length)
      keys.push(v.keys?.[i] ?? k)
    })
  }
  const key: FrameField = {
    name: keyField?.name ?? 'key',
    type: 'string',
    ...(keyField?.caption ? { caption: keyField.caption } : {}),
    ...(keyField?.entity ? { entity: keyField.entity } : {}),
    ...(keyField?.member ? { member: keyField.member } : {}),
    values: keys.map((k) => (k === null ? null : typeof k === 'string' ? k : String(k))),
  }
  return {
    fields: [key, ...vecs.map((v) => {
      const col = new Array<number | null>(keys.length).fill(null)
      v.index.forEach((k, i) => (col[order.get(k)!] = num(v.values[i] ?? null)))
      return fieldOf(v, col)
    })],
  }
}

const isExpression = (q: { source: string }): q is ExpressionQuery => q.source === 'expression'

/**
 * Results of the widget with its expression queries evaluated: in widget query order (an expression's result replaces any result of
 * its ref), results of unknown refs last. Returns `results` itself when the widget has no expression query.
 */
export const evaluateExpressions = (widget: DashboardWidget, results: readonly QueryResult[]): QueryResult[] => {
  const queries = widget.queries ?? []
  const expressions = queries.filter(isExpression)
  if (expressions.length === 0) return results as QueryResult[]
  const widgetId = results[0]?.widget ?? ''
  const refs = queries.map((q) => q.ref)
  const exprRefs = new Set(expressions.map((q) => q.ref))
  const known = new Map<string, QueryResult>()
  for (const r of results) if (!exprRefs.has(r.ref) && !known.has(r.ref)) known.set(r.ref, r)
  const dependencies: Record<string, string[]> = {}
  for (const q of expressions) {
    const p = parseCached(q.expression ?? '')
    dependencies[q.ref] = 'raw' in p ? [] : p.info.refs
  }
  const computed = new Map<string, QueryResult>()
  const failed = (ref: string, message: string): QueryResult => ({ widget: widgetId, ref, status: 'error', code: 'expression', message })

  const evaluate = (q: ExpressionQuery): QueryResult => {
    const done = computed.get(q.ref)
    if (done) return done
    // A placeholder guards against re-entry (cycles are rejected by the check anyway).
    computed.set(q.ref, failed(q.ref, t('dashexpr.error.cycle', { name: `$${q.ref}` })))
    const result = run(q)
    computed.set(q.ref, result)
    return result
  }
  const run = (q: ExpressionQuery): QueryResult => {
    const parsed = parseCached(q.expression ?? '')
    if ('raw' in parsed) return failed(q.ref, toExprError(parsed.raw).message)
    const problem = checkAst(parsed.ast, { kind: 'query', refs, self: q.ref, dependencies })
    if (problem) return failed(q.ref, toExprError(problem).message)
    try {
      const value = evalQueryNode(parsed.ast, (ref, field) => {
        const source = exprRefs.has(ref) ? evaluate(expressions.find((e) => e.ref === ref)!) : known.get(ref)
        return operandOf(source, ref, field)
      })
      return { widget: widgetId, ref: q.ref, status: 'ok', frame: frameOf(value, q) }
    } catch (e) {
      if (!(e instanceof OperandFailure)) throw e
      return e.forbidden ? { widget: widgetId, ref: q.ref, status: 'forbidden' } : failed(q.ref, e.message)
    }
  }

  const out: QueryResult[] = []
  const placed = new Set<QueryResult>()
  for (const q of queries) {
    if (isExpression(q)) {
      out.push(evaluate(q))
      continue
    }
    for (const r of results) {
      if (r.ref === q.ref && !placed.has(r)) {
        out.push(r)
        placed.add(r)
      }
    }
  }
  for (const r of results) if (!placed.has(r) && !exprRefs.has(r.ref)) out.push(r)
  return out
}
