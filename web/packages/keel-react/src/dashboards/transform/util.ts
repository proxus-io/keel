// Shared helpers of transformations: field lookup, row slicing, aggregates, failures.

import { t } from '../../i18n/i18n'
import { frameLength, type FrameValue } from '../data/frames'
import { findField } from '../expr/evalRow'
import { num } from '../expr/values'
import type { TransformAggregate } from '../model/doc'
import type { DataFrame, FrameField, QueryResult } from '../model/wire'

/** A transformation that cannot run: it is skipped and `message` (translated) is reported. */
export class TransformFailure {
  constructor(readonly message: string) {}
}

/** Output of one transformation: the new results, plus a non-fatal issue (applied, but something was dropped). */
export interface StepOutput {
  results: QueryResult[]
  issue?: string
}

export type OkResult = Extract<QueryResult, { status: 'ok' }>

export const isOk = (r: QueryResult): r is OkResult => r.status === 'ok'

/** The field `name` (name, else display label) or a TransformFailure naming it. */
export const requireField = (frame: DataFrame, name: string, ref: string): FrameField => {
  const f = findField(frame, name)
  if (!f) throw new TransformFailure(t('dashexpr.issue.missingField', { field: name, ref }))
  return f
}

/** Applies `fn` to the frame of every ok result (only `ref`'s when given). */
export const mapFrames = (results: QueryResult[], ref: string | undefined, fn: (frame: DataFrame, result: OkResult) => DataFrame): QueryResult[] =>
  results.map((r) => (isOk(r) && (ref === undefined || ref === '' || r.ref === ref) ? { ...r, frame: fn(r.frame, r) } : r))

const pick = <T>(values: readonly T[] | undefined, rows: readonly number[]): T[] | undefined =>
  values ? rows.map((i) => (values[i] ?? null) as T) : undefined

/** The frame restricted to `rows` (in that order); raw values follow. */
export const sliceRows = (frame: DataFrame, rows: readonly number[]): DataFrame => ({
  ...frame,
  fields: frame.fields.map((f) => {
    const raw = pick(f.raw, rows)
    return { ...f, values: pick(f.values, rows)!, ...(raw ? { raw } : {}) }
  }),
})

export const rowIndexes = (frame: DataFrame): number[] => Array.from({ length: frameLength(frame) }, (_, i) => i)

/** Display name of an aggregate field, as the server names them ("Sum(Price)", "Count"). */
export const aggregateName = (fn: TransformAggregate, field: string): string =>
  fn === 'count' ? 'Count' : `${fn[0]!.toUpperCase()}${fn.slice(1)}(${field})`

export const AGGREGATES: readonly TransformAggregate[] = ['count', 'sum', 'avg', 'min', 'max', 'first', 'last']

/** Aggregates the values of one group (count = rows; numeric aggregates ignore nulls; first / last = first / last non-null). */
export const aggregate = (fn: TransformAggregate, values: readonly FrameValue[]): FrameValue => {
  if (fn === 'count') return values.length
  if (fn === 'first') return values.find((v) => v !== null && v !== undefined) ?? null
  if (fn === 'last') {
    for (let i = values.length - 1; i >= 0; i--) if (values[i] !== null && values[i] !== undefined) return values[i]!
    return null
  }
  let acc: number | null = null
  let n = 0
  for (const v of values) {
    const x = num(v)
    if (x === null) continue
    n++
    acc = acc === null ? x : fn === 'min' ? Math.min(acc, x) : fn === 'max' ? Math.max(acc, x) : acc + x
  }
  if (acc === null) return null
  return fn === 'avg' ? acc / n : acc
}

/** A stable key of a value tuple (group / join / pivot keys). */
export const keyOf = (values: readonly FrameValue[]): string =>
  values.length === 1 ? `${typeof values[0]}:${String(values[0])}` : JSON.stringify(values)
