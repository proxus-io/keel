// Enum members arrive as their numeric values (group keys, row columns). For display, values of a field whose entity / member is an enum
// in the caller's meta become the translated captions; `raw` keeps the enum names, so a cross-filter or drill-down still sends a
// value the criteria language accepts.

import type { MetaDocument } from '../../api/types'
import { findEntity } from '../../model'
import type { DataFrame, FrameField, QueryResult } from '../model/wire'
import type { FrameValue } from './frames'

const decorateField = (field: FrameField, meta: MetaDocument): FrameField => {
  if (!field.entity || !field.member || (field.type !== 'number' && field.type !== 'string') || field.raw) return field
  if (!field.values.some((v) => typeof v === 'number')) return field
  const member = findEntity(meta, field.entity)?.members.find((m) => m.name === field.member)
  if (member?.dataType !== 'enum' || !member.enumValues?.length) return field
  const byValue = new Map(member.enumValues.map((e) => [e.value, e]))
  const raw: FrameValue[] = []
  const values = field.values.map((v) => {
    const e = typeof v === 'number' ? byValue.get(v) : undefined
    raw.push(e ? e.name : v)
    return e ? e.caption : v
  })
  return { ...field, type: 'string', values, raw }
}

const decorateFrame = (frame: DataFrame, meta: MetaDocument): DataFrame => {
  const fields = frame.fields.map((f) => decorateField(f, meta))
  return fields.every((f, i) => f === frame.fields[i]) ? frame : { ...frame, fields }
}

/** Results with enum values shown as captions (unchanged when no field is an enum or the meta is not loaded yet). */
export const withEnumCaptions = <R extends QueryResult[] | undefined>(results: R, meta: MetaDocument | undefined): R => {
  if (!meta || !results) return results
  let changed = false
  const out = results.map((r) => {
    if (r.status !== 'ok') return r
    const frame = decorateFrame(r.frame, meta)
    if (frame === r.frame) return r
    changed = true
    return { ...r, frame }
  })
  return (changed ? out : results) as R
}

/** The value to filter or link by: the enum name behind a caption, else the value itself. */
export const rawValueOf = (field: FrameField | undefined, value: FrameValue): FrameValue => {
  if (!field?.raw) return value
  const i = field.values.indexOf(value)
  return i >= 0 ? (field.raw[i] ?? value) : value
}
