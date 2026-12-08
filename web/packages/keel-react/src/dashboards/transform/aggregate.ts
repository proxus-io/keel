// Aggregating transformations: groupBy, reduce (all frames → one row per series), pivot.

import { t } from '../../i18n/i18n'
import { fieldLabel, frameLength, reduceValues, type FrameValue, type ReduceCalc } from '../data/frames'
import { num } from '../expr/values'
import type { GroupByTransformation, PivotTransformation, ReduceTransformation, TransformAggregate } from '../model/doc'
import type { DataFrame, FrameField, QueryResult } from '../model/wire'
import { AGGREGATES, TransformFailure, aggregate, aggregateName, isOk, keyOf, mapFrames, requireField, type StepOutput } from './util'

export const REDUCE_CALCS: readonly ReduceCalc[] = ['last', 'lastNotNull', 'first', 'min', 'max', 'mean', 'sum', 'count', 'delta', 'range']
export const MAX_PIVOT_COLUMNS = 200

const validFn = (fn: string | undefined): TransformAggregate => {
  const f = (fn ?? 'sum') as TransformAggregate
  if (!AGGREGATES.includes(f)) throw new TransformFailure(t('dashexpr.issue.unknownCalc', { calc: String(fn) }))
  return f
}

/** Groups of rows by the key fields' values, in first-seen order. */
const groupRows = (frame: DataFrame, keys: readonly FrameField[]): number[][] => {
  const groups = new Map<string, number[]>()
  const n = frameLength(frame)
  for (let i = 0; i < n; i++) {
    const k = keyOf(keys.map((f) => (f.values[i] ?? null) as FrameValue))
    const g = groups.get(k)
    if (g) g.push(i)
    else groups.set(k, [i])
  }
  return [...groups.values()]
}

const firstRows = (f: FrameField, groups: number[][]): FrameField => {
  const rows = groups.map((g) => g[0]!)
  return { ...f, values: rows.map((i) => f.values[i] ?? null), ...(f.raw ? { raw: rows.map((i) => f.raw![i] ?? null) } : {}) }
}

export const groupBy = (tr: GroupByTransformation, results: QueryResult[]): StepOutput => ({
  results: mapFrames(results, tr.ref, (frame, r) => {
    const keys = (tr.by ?? []).map((n) => requireField(frame, n, r.ref))
    const groups = groupRows(frame, keys)
    const names = new Set(keys.map((k) => k.name))
    const out: FrameField[] = keys.map((k) => firstRows(k, groups))
    for (const a of tr.aggregates ?? []) {
      const fn = validFn(a.fn)
      const src = fn === 'count' && !a.field ? undefined : requireField(frame, a.field, r.ref)
      const name = aggregateName(fn, src?.name ?? '')
      if (names.has(name)) continue
      names.add(name)
      const keepType = src && (fn === 'first' || fn === 'last')
      out.push({
        name,
        type: keepType ? src.type : 'number',
        ...(src?.caption ? { caption: aggregateName(fn, src.caption) } : {}),
        ...(src?.unit && fn !== 'count' ? { unit: src.unit } : {}),
        values: groups.map((g) => aggregate(fn, src ? g.map((i) => (src.values[i] ?? null) as FrameValue) : g.map(() => 1))),
      })
    }
    return { fields: out }
  }),
})

/** Replaces the ok results by `frame` (at the position of the first ok result, keeping its ref); others pass through. */
export const mergeInto = (results: QueryResult[], frame: DataFrame): QueryResult[] => {
  const first = results.findIndex(isOk)
  if (first < 0) return results
  const out: QueryResult[] = []
  results.forEach((r, i) => {
    if (i === first && isOk(r)) out.push({ widget: r.widget, ref: r.ref, status: 'ok', frame })
    else if (!isOk(r)) out.push(r)
  })
  return out
}

export const reduce = (tr: ReduceTransformation, results: QueryResult[]): StepOutput => {
  const calcs = tr.calcs ?? []
  if (calcs.length === 0) throw new TransformFailure(t('dashexpr.issue.noCalc'))
  for (const c of calcs) if (!REDUCE_CALCS.includes(c as ReduceCalc)) throw new TransformFailure(t('dashexpr.issue.unknownCalc', { calc: c }))
  const ok = results.filter(isOk)
  if (ok.length === 0) return { results }
  const series = ok.flatMap((r) => r.frame.fields.filter((f) => f.type === 'number' || f.type === 'boolean'))
  const units = new Set(series.map((f) => f.unit))
  const unit = units.size === 1 ? series[0]?.unit : undefined
  const fields: FrameField[] = [
    { name: 'Field', type: 'string', caption: t('dashexpr.reduce.field'), values: series.map(fieldLabel) },
    ...calcs.map((c): FrameField => ({
      name: c,
      type: 'number',
      caption: t(`dashexpr.calc.${c}`),
      ...(unit && c !== 'count' ? { unit } : {}),
      values: series.map((f) => reduceValues(f.values.map((v) => num(v as FrameValue)), c as ReduceCalc)),
    })),
  ]
  return { results: mergeInto(results, { fields }) }
}

export const pivot = (tr: PivotTransformation, results: QueryResult[]): StepOutput => {
  let dropped = 0
  const out = mapFrames(results, tr.ref, (frame, r) => {
    const rowField = requireField(frame, tr.row, r.ref)
    const colField = requireField(frame, tr.column, r.ref)
    const valueField = requireField(frame, tr.value, r.ref)
    const fn = validFn(tr.fn)
    const rowGroups = groupRows(frame, [rowField])
    const rowOf = new Map<number, number>()
    rowGroups.forEach((g, k) => g.forEach((i) => rowOf.set(i, k)))
    const columns = new Map<string, { value: FrameValue; cells: FrameValue[][] }>()
    const n = frameLength(frame)
    for (let i = 0; i < n; i++) {
      const value = (colField.values[i] ?? null) as FrameValue
      const k = keyOf([value])
      let col = columns.get(k)
      if (!col) {
        if (columns.size >= MAX_PIVOT_COLUMNS) {
          dropped++
          continue
        }
        col = { value, cells: rowGroups.map(() => []) }
        columns.set(k, col)
      }
      col.cells[rowOf.get(i)!]!.push((valueField.values[i] ?? null) as FrameValue)
    }
    const keepType = fn === 'first' || fn === 'last'
    const names = new Set([rowField.name])
    const fields: FrameField[] = [firstRows(rowField, rowGroups)]
    for (const col of columns.values()) {
      let name = col.value === null ? '—' : String(col.value)
      while (names.has(name)) name = `${name} `
      names.add(name)
      fields.push({
        name,
        type: keepType ? valueField.type : 'number',
        ...(valueField.unit && fn !== 'count' ? { unit: valueField.unit } : {}),
        values: col.cells.map((cell) => (cell.length === 0 ? null : aggregate(fn, cell))),
      })
    }
    return { fields }
  })
  return dropped > 0 ? { results: out, issue: t('dashexpr.issue.tooManyColumns', { max: MAX_PIVOT_COLUMNS }) } : { results: out }
}
