// Row-context evaluation (transformations): column-wise over one frame. Bare identifiers and [bracketed] names resolve to a field by
// name, else by display label; reducers broadcast the column's value to every row; series functions run over row order.

import { fieldLabel, frameLength, timeFieldOf } from '../data/frames'
import type { DataFrame, FrameField } from '../model/wire'
import { checkAst, toExprError } from './check'
import { isReducerCall } from './functions'
import type { ExprError, ExprNode } from './index'
import { parseCached } from './parser'
import { ELEMENTWISE, binary, num, reduceColumn, seriesColumn, unary, type Value } from './values'

export type RowEvalResult = { values: Value[] } | { error: ExprError } | { missingField: string }

/** The field `name` of a frame: by name, else by display label (caption, "name · series"). */
export const findField = (frame: DataFrame, name: string): FrameField | undefined =>
  frame.fields.find((f) => f.name === name) ?? frame.fields.find((f) => fieldLabel(f) === name)

class MissingField {
  constructor(readonly name: string) {}
}

const evalNode = (node: ExprNode, frame: DataFrame, n: number): Value[] => {
  const fill = (v: Value): Value[] => new Array<Value>(n).fill(v)
  switch (node.kind) {
    case 'number':
    case 'string':
    case 'bool':
      return fill(node.value)
    case 'null':
      return fill(null)
    case 'ref':
      return fill(null) // rejected by the check (refInRow)
    case 'field': {
      const f = findField(frame, node.name)
      if (!f) throw new MissingField(node.name)
      const out = new Array<Value>(n)
      for (let i = 0; i < n; i++) out[i] = (f.values[i] ?? null) as Value
      return out
    }
    case 'unary': {
      const a = evalNode(node.arg, frame, n)
      return a.map((v) => unary(node.op, v))
    }
    case 'binary': {
      const a = evalNode(node.left, frame, n)
      const b = evalNode(node.right, frame, n)
      const out = new Array<Value>(n)
      for (let i = 0; i < n; i++) out[i] = binary(node.op, a[i]!, b[i]!)
      return out
    }
    case 'call': {
      const args = node.args.map((a) => evalNode(a, frame, n))
      if (isReducerCall(node.name, args.length)) return fill(reduceColumn(node.name, args[0]!))
      if (node.name === 'delta' || node.name === 'rate' || node.name === 'cumsum' || node.name === 'movingavg') {
        const time = node.name === 'rate' ? timeFieldOf(frame) : undefined
        const times = time ? time.values.map((v) => (typeof v === 'number' ? v : typeof v === 'string' ? Date.parse(v) : null)) : null
        return seriesColumn(node.name, args[0]!, times, node.name === 'movingavg' ? num(args[1]![0]) : null)
      }
      const fn = ELEMENTWISE[node.name]
      if (!fn) return fill(null)
      const out = new Array<Value>(n)
      const row = new Array<Value>(args.length)
      for (let i = 0; i < n; i++) {
        for (let k = 0; k < args.length; k++) row[k] = args[k]![i]!
        out[i] = fn(row)
      }
      return out
    }
  }
}

/** Evaluates a row expression over every row of `frame` (parse and check errors, missing fields reported, never thrown). */
export const evaluateRows = (source: string, frame: DataFrame): RowEvalResult => {
  const parsed = parseCached(source)
  if ('raw' in parsed) return { error: toExprError(parsed.raw) }
  const problem = checkAst(parsed.ast, { kind: 'row' })
  if (problem) return { error: toExprError(problem) }
  try {
    return { values: evalNode(parsed.ast, frame, frameLength(frame)) }
  } catch (e) {
    if (e instanceof MissingField) return { missingField: e.name }
    throw e
  }
}
