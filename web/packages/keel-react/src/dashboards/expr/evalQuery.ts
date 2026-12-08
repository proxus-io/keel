// Query-context evaluation (expression queries): $A is the set of numeric vectors of query A's frame. Vectors pair by label (a set
// with one vector is broadcast), points by index (inner join on time / category); scalars (totals, reducers) broadcast to every point.

import { t } from '../../i18n/i18n'
import { fieldLabel, frameLength, timeFieldOf } from '../data/frames'
import type { DataFrame, FrameField, QueryResult } from '../model/wire'
import { isReducerCall } from './functions'
import type { ExprNode } from './index'
import { ELEMENTWISE, binary, num, reduceColumn, seriesColumn, unary, type Value } from './values'

export type VecKind = 'time' | 'category' | 'scalar'

/** One series of an operand: values over an index (epoch ms for time, category keys for groups, none for scalars). */
export interface Vec {
  label: string
  kind: VecKind
  index: readonly (number | string)[]
  values: readonly Value[]
  /** Display text of the series (caption of the source field, or the split key). */
  display: string
  /** The key field of a category vector (output key field name / caption). */
  keyField?: FrameField
  /** The original category values (index holds their string form). */
  keys?: readonly Value[]
}

export type QVal = { t: 'const'; v: Value } | { t: 'set'; vecs: Vec[] }

/** Why an operand cannot be used: a forbidden result makes the expression forbidden, anything else an error. */
export class OperandFailure {
  constructor(readonly forbidden: boolean, readonly message: string) {}
}

const isNumeric = (f: FrameField): boolean => f.type === 'number' || f.type === 'boolean'

interface Sourced {
  vec: Vec
  field: FrameField
}

const vectorsOf = (frame: DataFrame): Sourced[] => {
  const fields: FrameField[] = []
  const vecs: Vec[] = []
  const time = timeFieldOf(frame)
  if (time) {
    const times = time.values.map((v) => (typeof v === 'number' ? v : typeof v === 'string' ? Date.parse(v) : NaN))
    for (const f of frame.fields) {
      if (f === time || !isNumeric(f)) continue
      fields.push(f)
      vecs.push({ label: f.series ?? f.name, kind: 'time', index: times, values: f.values, display: f.series ?? fieldLabel(f) })
    }
  } else {
    const key = frame.fields.find((f) => f.type === 'string') ?? frame.fields.find((f) => f.type === 'id')
    const rows = frameLength(frame)
    const numeric = frame.fields.filter(isNumeric)
    if (key) {
      const keys = Array.from({ length: rows }, (_, i) => (key.values[i] ?? null) as Value)
      const index = keys.map((v) => (v === null ? '' : String(v)))
      for (const f of numeric) {
        fields.push(f)
        vecs.push({ label: f.name, kind: 'category', index, values: f.values, display: fieldLabel(f), keyField: key, keys })
      }
    } else if (rows === 1) {
      for (const f of numeric) {
        fields.push(f)
        vecs.push({ label: f.name, kind: 'scalar', index: [], values: [f.values[0] ?? null], display: fieldLabel(f) })
      }
    } else {
      const index = Array.from({ length: rows }, (_, i) => i)
      for (const f of numeric) {
        fields.push(f)
        vecs.push({ label: f.name, kind: 'category', index, values: f.values, display: fieldLabel(f), keys: index })
      }
    }
  }
  return vecs.map((vec, i) => ({ vec, field: fields[i]! }))
}

/** Labels must be unique within an operand (pairing key): split fields with the same series key fall back to "name · series". Applied
 * after a field selection, so `$A["Max(Value)"] - $A["Min(Value)"]` still pairs each machine's max with its own min. */
const uniqueLabels = (sourced: readonly Sourced[]): Vec[] => {
  const counts = new Map<string, number>()
  for (const s of sourced) counts.set(s.vec.label, (counts.get(s.vec.label) ?? 0) + 1)
  return sourced.map((s) => ((counts.get(s.vec.label) ?? 0) > 1 ? { ...s.vec, label: `${s.field.name} · ${s.vec.label}`, display: fieldLabel(s.field) } : s.vec))
}

const cachedVectors = new WeakMap<DataFrame, Sourced[]>()

/** The operand of `$ref` / `$ref.field` from a result (throws OperandFailure). */
export const operandOf = (result: QueryResult | undefined, ref: string, field: string | undefined): QVal => {
  if (!result) throw new OperandFailure(false, t('dashexpr.result.operandMissing', { ref }))
  if (result.status === 'forbidden') throw new OperandFailure(true, t('dashexpr.result.forbidden', { ref }))
  if (result.status === 'error') throw new OperandFailure(false, t('dashexpr.result.operandError', { ref, message: result.message }))
  let all = cachedVectors.get(result.frame)
  if (!all) {
    all = vectorsOf(result.frame)
    cachedVectors.set(result.frame, all)
  }
  if (field === undefined) return { t: 'set', vecs: uniqueLabels(all) }
  let picked = all.filter((s) => s.field.name === field)
  if (picked.length === 0) picked = all.filter((s) => fieldLabel(s.field) === field || s.vec.label === field)
  if (picked.length === 0) throw new OperandFailure(false, t('dashexpr.result.unknownField', { ref, field }))
  return { t: 'set', vecs: uniqueLabels(picked) }
}

const sameIndex = (a: readonly (number | string)[], b: readonly (number | string)[]): boolean => {
  if (a === b) return true
  if (a.length !== b.length) return false
  for (let i = 0; i < a.length; i++) if (a[i] !== b[i]) return false
  return true
}

type Item = { c: Value } | { vec: Vec }

/** Combines the aligned items of one group point by point: scalars broadcast, other vectors inner-joined on the first one's index. */
const combine = (items: Item[], fn: (args: Value[]) => Value, meta: Vec): Vec => {
  const args = new Array<Value>(items.length)
  const base = items.find((it): it is { vec: Vec } => 'vec' in it && it.vec.kind !== 'scalar')?.vec
  if (!base) {
    items.forEach((it, k) => (args[k] = 'c' in it ? it.c : (it.vec.values[0] ?? null)))
    return { ...meta, kind: 'scalar', index: [], values: [fn(args)], keys: undefined }
  }
  // Per item: a constant, the same index as base (positions shared), or a lookup of base's index values.
  type Plan = { k: 'c'; c: Value } | { k: 'same'; values: readonly Value[] } | { k: 'lookup'; at: Map<number | string, number>; values: readonly Value[] }
  const plans = items.map((it): Plan => {
    if ('c' in it) return { k: 'c', c: it.c }
    const v = it.vec
    if (v.kind === 'scalar') return { k: 'c', c: v.values[0] ?? null }
    if (sameIndex(v.index, base.index)) return { k: 'same', values: v.values }
    const at = new Map<number | string, number>()
    v.index.forEach((x, i) => at.set(x, i))
    return { k: 'lookup', at, values: v.values }
  })
  const joined = plans.some((p) => p.k === 'lookup')
  const n = base.index.length
  const values: Value[] = []
  const index: (number | string)[] | null = joined ? [] : null
  const keys: Value[] | null = joined && base.keys ? [] : null
  outer: for (let i = 0; i < n; i++) {
    for (let k = 0; k < plans.length; k++) {
      const p = plans[k]!
      if (p.k === 'c') args[k] = p.c
      else if (p.k === 'same') args[k] = p.values[i] ?? null
      else {
        const j = p.at.get(base.index[i]!)
        if (j === undefined) continue outer
        args[k] = p.values[j] ?? null
      }
    }
    values.push(fn(args))
    if (index) index.push(base.index[i]!)
    if (keys) keys.push(base.keys![i] ?? null)
  }
  return { ...meta, kind: base.kind, index: index ?? base.index, values, keyField: base.keyField ?? meta.keyField, keys: keys ?? base.keys }
}

/** Applies `fn` point-wise over aligned arguments: vectors pair by label (one-vector sets broadcast), then join by index. */
export const alignN = (vals: QVal[], fn: (args: Value[]) => Value): QVal => {
  const sets = vals.filter((v): v is { t: 'set'; vecs: Vec[] } => v.t === 'set')
  if (sets.length === 0) return { t: 'const', v: fn(vals.map((v) => (v as { v: Value }).v)) }
  if (sets.some((s) => s.vecs.length === 0)) return { t: 'set', vecs: [] }
  const driver = sets.find((s) => s.vecs.length > 1)
  const out: Vec[] = []
  if (!driver) {
    const items = vals.map((v): Item => (v.t === 'const' ? { c: v.v } : { vec: v.vecs[0]! }))
    out.push(combine(items, fn, sets[0]!.vecs[0]!))
    return { t: 'set', vecs: out }
  }
  const byLabel = sets.map((s) => (s.vecs.length > 1 ? new Map(s.vecs.map((v) => [v.label, v])) : null))
  for (const d of driver.vecs) {
    const items: Item[] = []
    let missing = false
    for (const v of vals) {
      if (v.t === 'const') {
        items.push({ c: v.v })
        continue
      }
      const map = byLabel[sets.indexOf(v)]
      const vec = map ? map.get(d.label) : v.vecs[0]
      if (!vec) {
        missing = true
        break
      }
      items.push({ vec })
    }
    if (!missing) out.push(combine(items, fn, d))
  }
  return { t: 'set', vecs: out }
}

const SERIES = new Set(['delta', 'rate', 'cumsum', 'movingavg'])

/** Evaluates a checked AST; `operand` resolves $refs (throws OperandFailure). */
export const evalQueryNode = (node: ExprNode, operand: (ref: string, field: string | undefined) => QVal): QVal => {
  const recur = (n: ExprNode): QVal => evalQueryNode(n, operand)
  switch (node.kind) {
    case 'number':
    case 'string':
    case 'bool':
      return { t: 'const', v: node.value }
    case 'null':
    case 'field':
      return { t: 'const', v: null }
    case 'ref':
      return operand(node.ref, node.field)
    case 'unary': {
      const op = node.op
      return alignN([recur(node.arg)], (a) => unary(op, a[0]!))
    }
    case 'binary': {
      const op = node.op
      return alignN([recur(node.left), recur(node.right)], (a) => binary(op, a[0]!, a[1]!))
    }
    case 'call': {
      const args = node.args.map(recur)
      const name = node.name
      if (isReducerCall(name, args.length)) {
        const a = args[0]!
        if (a.t === 'const') return { t: 'const', v: reduceColumn(name, [a.v]) }
        return { t: 'set', vecs: a.vecs.map((v) => ({ ...v, kind: 'scalar', index: [], keys: undefined, values: [reduceColumn(name, v.values)] })) }
      }
      if (SERIES.has(name)) {
        const a = args[0]!
        const w = args[1]
        const n = w === undefined ? null : w.t === 'const' ? num(w.v) : num(w.vecs[0]?.values[0])
        if (a.t === 'const') return { t: 'const', v: name === 'cumsum' || name === 'movingavg' ? num(a.v) : null }
        return { t: 'set', vecs: a.vecs.map((v) => ({ ...v, values: seriesColumn(name, v.values, v.kind === 'time' ? v.index as number[] : null, n) })) }
      }
      const fn = ELEMENTWISE[name]
      return fn ? alignN(args, fn) : { t: 'const', v: null }
    }
  }
}
