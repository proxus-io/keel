// join: all ok frames into one on a field (default: the time field); outer (default) keeps every key, inner only keys in every frame.

import { t } from '../../i18n/i18n'
import { frameLength, timeFieldOf, type FrameValue } from '../data/frames'
import type { JoinTransformation } from '../model/doc'
import type { FrameField, QueryResult } from '../model/wire'
import { mergeInto } from './aggregate'
import { TransformFailure, isOk, keyOf, requireField, type StepOutput } from './util'

export const join = (tr: JoinTransformation, results: QueryResult[]): StepOutput => {
  const ok = results.filter(isOk)
  if (ok.length < 2) return { results }
  const sides = ok.map((r) => {
    const key = tr.on ? requireField(r.frame, tr.on, r.ref) : timeFieldOf(r.frame)
    if (!key) throw new TransformFailure(t('dashexpr.issue.noTimeField', { ref: r.ref }))
    const rows = new Map<string, number>()
    const n = frameLength(r.frame)
    for (let i = 0; i < n; i++) {
      const k = keyOf([(key.values[i] ?? null) as FrameValue])
      if (!rows.has(k)) rows.set(k, i)
    }
    return { result: r, key, rows }
  })
  // Keys in first-seen order (time keys ascending), with their value.
  const keys = new Map<string, FrameValue>()
  for (const s of sides) {
    s.rows.forEach((i, k) => {
      if (!keys.has(k)) keys.set(k, (s.key.values[i] ?? null) as FrameValue)
    })
  }
  let order = [...keys.keys()]
  if (tr.mode === 'inner') order = order.filter((k) => sides.every((s) => s.rows.has(k)))
  if (sides.every((s) => s.key.type === 'time')) {
    const ms = (v: FrameValue): number => (typeof v === 'number' ? v : typeof v === 'string' ? Date.parse(v) : NaN)
    order.sort((a, b) => ms(keys.get(a)!) - ms(keys.get(b)!))
  }
  const firstKey = sides[0]!.key
  const { raw: _raw, ...keyMeta } = firstKey
  const fields: FrameField[] = [{ ...keyMeta, values: order.map((k) => keys.get(k)!) }]
  const names = new Set([firstKey.name])
  for (const s of sides) {
    const at = order.map((k) => s.rows.get(k))
    for (const f of s.result.frame.fields) {
      if (f === s.key) continue
      let name = f.name
      if (names.has(name)) name = `${f.name} (${s.result.ref})`
      for (let n = 2; names.has(name); n++) name = `${f.name} (${s.result.ref} ${n})`
      names.add(name)
      const values = at.map((i) => (i === undefined ? null : (f.values[i] ?? null)))
      const raw = f.raw ? at.map((i) => (i === undefined ? null : (f.raw![i] ?? null))) : undefined
      fields.push({ ...f, name, values, ...(raw ? { raw } : {}) })
    }
  }
  return { results: mergeInto(results, { fields }) }
}
