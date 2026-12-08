// Row-wise transformations: calculateField, filterRows, organize, sortBy, limit.

import { currentLocale, t } from '../../i18n/i18n'
import { frameLength, type FrameValue } from '../data/frames'
import { evaluateRows, findField } from '../expr/evalRow'
import { num, truthy, type Value } from '../expr/values'
import { localText } from '../format/fieldConfig'
import type { CalculateFieldTransformation, FilterRowsTransformation, LimitTransformation, OrganizeTransformation, SortByTransformation } from '../model/doc'
import type { DataFrame, FrameField, QueryResult } from '../model/wire'
import { TransformFailure, mapFrames, requireField, rowIndexes, sliceRows, type StepOutput } from './util'

const MAX_ALIAS = 64

const evaluate = (expression: string, frame: DataFrame, ref: string): Value[] => {
  const r = evaluateRows(expression ?? '', frame)
  if ('error' in r) throw new TransformFailure(t('dashexpr.issue.expression', { message: r.error.message }))
  if ('missingField' in r) throw new TransformFailure(t('dashexpr.issue.missingField', { field: r.missingField, ref }))
  return r.values
}

export const calculateField = (tr: CalculateFieldTransformation, results: QueryResult[]): StepOutput => ({
  results: mapFrames(results, tr.ref, (frame, r) => {
    const values = evaluate(tr.expression, frame, r.ref)
    const text = values.some((v) => typeof v === 'string')
    const name = (tr.alias?.trim() || tr.expression).slice(0, MAX_ALIAS)
    const field: FrameField = {
      name,
      type: text ? 'string' : 'number',
      ...(tr.unit ? { unit: tr.unit } : {}),
      values: text ? values.map((v) => (v === null ? null : String(v))) : values.map(num),
    }
    const kept = tr.replace ? frame.fields.filter((f) => f.type === 'time' || f.type === 'string' || f.type === 'id') : frame.fields
    const at = kept.findIndex((f) => f.name === name)
    const fields = at >= 0 ? kept.map((f, i) => (i === at ? field : f)) : [...kept, field]
    return { ...frame, fields }
  }),
})

export const filterRows = (tr: FilterRowsTransformation, results: QueryResult[]): StepOutput => ({
  results: mapFrames(results, tr.ref, (frame, r) => {
    const values = evaluate(tr.expression, frame, r.ref)
    const rows: number[] = []
    values.forEach((v, i) => truthy(v) && rows.push(i))
    return sliceRows(frame, rows)
  }),
})

export const organize = (tr: OrganizeTransformation, results: QueryResult[]): StepOutput => ({
  results: mapFrames(results, tr.ref, (frame) => {
    // Missing fields are ignored: an organize step stays valid when a query no longer returns a field.
    const excluded = new Set((tr.exclude ?? []).map((n) => findField(frame, n)).filter((f): f is FrameField => !!f))
    const renames = new Map<FrameField, string>()
    for (const [n, text] of Object.entries(tr.rename ?? {})) {
      const f = findField(frame, n)
      const caption = localText(text)
      if (f && caption) renames.set(f, caption)
    }
    const first = (tr.order ?? []).map((n) => findField(frame, n)).filter((f): f is FrameField => !!f && !excluded.has(f))
    const ordered = [...new Set(first), ...frame.fields.filter((f) => !excluded.has(f) && !first.includes(f))]
    return { ...frame, fields: ordered.map((f) => (renames.has(f) ? { ...f, caption: renames.get(f)! } : f)) }
  }),
})

/** Compares two cell values: numbers / times / booleans numerically, strings with the UI locale; null handled by the caller. */
export const compareValues = (a: FrameValue, b: FrameValue, collator: Intl.Collator): number => {
  if (typeof a === 'string' && typeof b === 'string') return collator.compare(a, b)
  const x = num(a)
  const y = num(b)
  if (x !== null && y !== null) return x - y
  return collator.compare(String(a), String(b))
}

export const sortBy = (tr: SortByTransformation, results: QueryResult[]): StepOutput => ({
  results: mapFrames(results, tr.ref, (frame, r) => {
    const field = requireField(frame, tr.field, r.ref)
    const collator = new Intl.Collator(currentLocale(), { numeric: true })
    const sign = tr.desc ? -1 : 1
    const rows = rowIndexes(frame).sort((i, j) => {
      const a = (field.values[i] ?? null) as FrameValue
      const b = (field.values[j] ?? null) as FrameValue
      if (a === null || b === null) return a === b ? i - j : a === null ? 1 : -1
      return sign * compareValues(a, b, collator) || i - j
    })
    return sliceRows(frame, rows)
  }),
})

export const limit = (tr: LimitTransformation, results: QueryResult[]): StepOutput => {
  const count = Math.max(1, Math.min(10_000, Math.trunc(Number(tr.count) || 1)))
  return {
    results: mapFrames(results, tr.ref, (frame) => (frameLength(frame) <= count ? frame : sliceRows(frame, rowIndexes(frame).slice(0, count)))),
  }
}
