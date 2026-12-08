// Client-side shape check of a dashboard document (JSON view, file import, drafts). The server validates again; this catches mistakes
// early and reports them by path with a translatable code (dashbuild.json.err.<code>).

import { DASHBOARD_SCHEMA, type DashboardDoc } from '../../model/doc'
import { TRANSFORMATION_KINDS } from '../../transform'
import { GRID_COLUMNS } from './docOps'

export type DocProblemCode =
  | 'json' | 'notObject' | 'schema' | 'required' | 'type' | 'enum' | 'id' | 'unknownElement' | 'duplicate' | 'range'

export interface DocProblem {
  path: string
  code: DocProblemCode
}

export type DocValidation = { ok: true; doc: DashboardDoc } | { ok: false; problems: DocProblem[] }

const ID = /^[A-Za-z][A-Za-z0-9_-]{0,63}$/
const SOURCES = ['entity', 'telemetry', 'latest', 'objectSeries', 'alarms', 'expression'] as const
const MAX_TRANSFORMATIONS = 20
const VARIABLE_KINDS = ['object', 'choice', 'text'] as const
const MAX_PROBLEMS = 50

type Obj = Record<string, unknown>
const isObj = (v: unknown): v is Obj => typeof v === 'object' && v !== null && !Array.isArray(v)
const isLocalText = (v: unknown) => typeof v === 'string' || (isObj(v) && Object.values(v).every((s) => typeof s === 'string'))
const isInt = (v: unknown): v is number => typeof v === 'number' && Number.isInteger(v)

class Checker {
  readonly problems: DocProblem[] = []
  add(path: string, code: DocProblemCode) {
    if (this.problems.length < MAX_PROBLEMS) this.problems.push({ path, code })
  }
  str(o: Obj, key: string, path: string, required = true): boolean {
    if (o[key] === undefined) {
      if (required) this.add(`${path}.${key}`, 'required')
      return !required
    }
    if (typeof o[key] !== 'string') {
      this.add(`${path}.${key}`, 'type')
      return false
    }
    return true
  }
}

const checkQuery = (c: Checker, q: unknown, path: string) => {
  if (!isObj(q)) return c.add(path, 'notObject')
  c.str(q, 'ref', path)
  if (!(SOURCES as readonly unknown[]).includes(q.source)) return c.add(`${path}.source`, 'enum')
  if (q.source === 'expression') return void c.str(q, 'expression', path)
  if (q.source !== 'alarms') c.str(q, 'entity', path)
  if ((q.source === 'telemetry' || q.source === 'objectSeries') && !Array.isArray(q.series)) c.add(`${path}.series`, 'required')
  if (q.source === 'objectSeries' && q.id === undefined) c.add(`${path}.id`, 'required')
  if (q.source === 'latest' && q.ids === undefined) c.add(`${path}.ids`, 'required')
}

const checkTransformations = (c: Checker, list: unknown, path: string) => {
  if (list === undefined) return
  if (!Array.isArray(list)) return c.add(path, 'type')
  if (list.length > MAX_TRANSFORMATIONS) c.add(path, 'range')
  list.forEach((tr, i) => {
    if (!isObj(tr)) return c.add(`${path}[${i}]`, 'notObject')
    if (!(TRANSFORMATION_KINDS as readonly unknown[]).includes(tr.kind)) c.add(`${path}[${i}].kind`, 'enum')
  })
}

const checkWidget = (c: Checker, w: unknown, path: string) => {
  if (!isObj(w)) return c.add(path, 'notObject')
  if (!c.str(w, 'type', path)) return
  if (w.title !== undefined && !isLocalText(w.title)) c.add(`${path}.title`, 'type')
  if (w.options !== undefined && !isObj(w.options)) c.add(`${path}.options`, 'type')
  if (w.fieldConfig !== undefined && !isObj(w.fieldConfig)) c.add(`${path}.fieldConfig`, 'type')
  checkTransformations(c, w.transformations, `${path}.transformations`)
  if (w.queries === undefined) return
  if (!Array.isArray(w.queries)) return c.add(`${path}.queries`, 'type')
  const refs = new Set<unknown>()
  w.queries.forEach((q, i) => {
    checkQuery(c, q, `${path}.queries[${i}]`)
    if (isObj(q)) {
      if (refs.has(q.ref)) c.add(`${path}.queries[${i}].ref`, 'duplicate')
      refs.add(q.ref)
    }
  })
}

const checkLayout = (c: Checker, layout: unknown, elements: Obj) => {
  if (!isObj(layout)) return c.add('layout', 'required')
  if (layout.kind !== 'grid') c.add('layout.kind', 'enum')
  if (!Array.isArray(layout.sections)) return c.add('layout.sections', 'required')
  const sectionIds = new Set<unknown>()
  const placed = new Set<unknown>()
  layout.sections.forEach((s, si) => {
    const path = `layout.sections[${si}]`
    if (!isObj(s)) return c.add(path, 'notObject')
    if (c.str(s, 'id', path) && sectionIds.has(s.id)) c.add(`${path}.id`, 'duplicate')
    sectionIds.add(s.id)
    if (s.title !== undefined && !isLocalText(s.title)) c.add(`${path}.title`, 'type')
    if (!Array.isArray(s.items)) return c.add(`${path}.items`, 'required')
    s.items.forEach((item, ii) => {
      const ip = `${path}.items[${ii}]`
      if (!isObj(item)) return c.add(ip, 'notObject')
      if (typeof item.element !== 'string' || !(item.element in elements)) c.add(`${ip}.element`, 'unknownElement')
      else if (placed.has(item.element)) c.add(`${ip}.element`, 'duplicate')
      placed.add(item.element)
      for (const k of ['x', 'y', 'w', 'h'] as const) if (!isInt(item[k])) c.add(`${ip}.${k}`, 'type')
      if (isInt(item.x) && isInt(item.w) && (item.x < 0 || item.w < 1 || item.x + item.w > GRID_COLUMNS)) c.add(`${ip}.w`, 'range')
      if ((isInt(item.y) && item.y < 0) || (isInt(item.h) && item.h < 1)) c.add(`${ip}.h`, 'range')
    })
  })
}

const checkVariables = (c: Checker, variables: unknown) => {
  if (variables === undefined) return
  if (!Array.isArray(variables)) return c.add('variables', 'type')
  const names = new Set<unknown>()
  variables.forEach((v, i) => {
    const path = `variables[${i}]`
    if (!isObj(v)) return c.add(path, 'notObject')
    if (typeof v.name !== 'string' || !ID.test(v.name)) c.add(`${path}.name`, 'id')
    else if (names.has(v.name)) c.add(`${path}.name`, 'duplicate')
    names.add(v.name)
    if (!(VARIABLE_KINDS as readonly unknown[]).includes(v.kind)) c.add(`${path}.kind`, 'enum')
    if (v.kind === 'object') c.str(v, 'entity', path)
    if (v.kind === 'choice' && !Array.isArray(v.options)) c.add(`${path}.options`, 'required')
  })
}

/** Validates an already parsed value. */
export const validateDoc = (value: unknown): DocValidation => {
  const c = new Checker()
  if (!isObj(value)) return { ok: false, problems: [{ path: '', code: 'notObject' }] }
  if (value.schema !== DASHBOARD_SCHEMA) c.add('schema', 'schema')
  if (value.title === undefined) c.add('title', 'required')
  else if (!isLocalText(value.title)) c.add('title', 'type')
  if (value.tags !== undefined && !(Array.isArray(value.tags) && value.tags.every((t) => typeof t === 'string'))) c.add('tags', 'type')
  if (value.folder !== undefined && typeof value.folder !== 'string') c.add('folder', 'type')
  if (!isObj(value.time)) c.add('time', 'required')
  else c.str(value.time, 'from', 'time')
  const elements = isObj(value.elements) ? value.elements : null
  if (!elements) c.add('elements', 'required')
  else {
    for (const [id, w] of Object.entries(elements)) {
      if (!ID.test(id)) c.add(`elements.${id}`, 'id')
      checkWidget(c, w, `elements.${id}`)
    }
  }
  checkLayout(c, value.layout, elements ?? {})
  checkVariables(c, value.variables)
  if (value.context !== undefined && !(isObj(value.context) && typeof value.context.entity === 'string')) c.add('context.entity', 'required')
  return c.problems.length === 0 ? { ok: true, doc: value as unknown as DashboardDoc } : { ok: false, problems: c.problems }
}

/** Parses JSON text and validates it. */
export const parseDoc = (text: string): DocValidation => {
  let value: unknown
  try {
    value = JSON.parse(text)
  } catch {
    return { ok: false, problems: [{ path: '', code: 'json' }] }
  }
  return validateDoc(value)
}
