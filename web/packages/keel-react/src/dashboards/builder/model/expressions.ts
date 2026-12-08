// Editing helpers of dashboard expressions (pure, no engine calls): a tolerant tokenizer for syntax highlighting (also of half-typed
// text), the autocomplete context at the caret, completion items, field tokens, query summaries and expression query helpers. Parsing and
// checking belong to the engine (../../expr); these only have to look right while the user types.

import type { MetaDocument } from '../../../api/types'
import { t } from '../../../i18n/i18n'
import { findEntity } from '../../../model'
import type { ExprContext, ExprFunction } from '../../expr'
import type { ExpressionQuery, WidgetQuery } from '../../model/doc'
import { nextRef } from './queryModel'

export type TokenKind = 'ws' | 'number' | 'string' | 'ref' | 'field' | 'function' | 'keyword' | 'ident' | 'operator' | 'punct' | 'unknown'

export interface Token {
  kind: TokenKind
  text: string
  start: number
}

const KEYWORDS = new Set(['and', 'or', 'not', 'true', 'false', 'null'])
const IDENT = /^[A-Za-z_][A-Za-z0-9_]*$/

const RULES: [TokenKind | 'name', RegExp][] = [
  ['ws', /^\s+/],
  ['number', /^[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?/],
  ['string', /^"(?:[^"\\]|\\.)*"?|^'(?:[^'\\]|\\.)*'?/],
  ['ref', /^\$(?:[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*|\.|\[(?:"(?:[^"\\]|\\.)*"?|'(?:[^'\\]|\\.)*'?)?\]?)?)?/],
  ['field', /^\[[^\]]*\]?/],
  ['name', /^[A-Za-z_][A-Za-z0-9_]*/],
  ['operator', /^(?:==|!=|<=|>=|&&|\|\||[-+*/%^<>!])/],
  ['punct', /^[(),]/],
]

/** Splits `source` into tokens covering every character (unknown characters included), for highlighting. */
export const tokenize = (source: string, context: ExprContext['kind'] = 'query'): Token[] => {
  const tokens: Token[] = []
  let at = 0
  while (at < source.length) {
    const rest = source.slice(at)
    let matched = false
    for (const [kind, re] of RULES) {
      const m = re.exec(rest)
      if (!m || !m[0]) continue
      let k: TokenKind
      if (kind === 'name') {
        const next = /^\s*\(/.test(rest.slice(m[0].length))
        k = KEYWORDS.has(m[0]) ? 'keyword' : next ? 'function' : context === 'row' ? 'field' : 'ident'
      } else k = kind
      tokens.push({ kind: k, text: m[0], start: at })
      at += m[0].length
      matched = true
      break
    }
    if (!matched) {
      tokens.push({ kind: 'unknown', text: source[at]!, start: at })
      at++
    }
  }
  return tokens
}

/** Query refs an expression uses ($A, $B.field → A, B), distinct in order; works on half-typed text. */
export const referencedRefs = (expression: string): string[] => {
  const refs: string[] = []
  for (const tok of tokenize(expression)) {
    const ref = tok.kind === 'ref' ? /^\$([A-Za-z_][A-Za-z0-9_]*)/.exec(tok.text)?.[1] : undefined
    if (ref && !refs.includes(ref)) refs.push(ref)
  }
  return refs
}

/** A field as it is written in a row expression: bare when it is an identifier, else in brackets ([Sum(Price)]). */
export const fieldToken = (name: string): string => (IDENT.test(name) && !KEYWORDS.has(name) ? name : `[${name}]`)

export type Completion =
  | { type: 'ref'; prefix: string; from: number; to: number }
  | { type: 'refField'; ref: string; prefix: string; from: number; to: number }
  | { type: 'field'; prefix: string; from: number; to: number }
  | { type: 'ident'; prefix: string; from: number; to: number }

const inString = (source: string, caret: number): boolean =>
  tokenize(source).some((tok) => {
    if (tok.kind !== 'string' || caret <= tok.start) return false
    const end = tok.start + tok.text.length
    const closed = tok.text.length >= 2 && tok.text.endsWith(tok.text[0]!)
    return caret < end || (caret === end && !closed)
  })

/** What to complete at `caret` (null: nothing). `force` (Ctrl+Space) offers identifiers also without a typed prefix. */
export const completionAt = (source: string, caret: number, context: ExprContext['kind'], force = false): Completion | null => {
  if (inString(source, caret)) return null
  const before = source.slice(0, caret)
  const tail = /^[A-Za-z0-9_]*/.exec(source.slice(caret))![0].length
  if (context === 'query') {
    const rf = /\$([A-Za-z_][A-Za-z0-9_]*)\.([A-Za-z0-9_]*)$/.exec(before)
    if (rf) return { type: 'refField', ref: rf[1]!, prefix: rf[2]!, from: caret - rf[2]!.length, to: caret + tail }
    const r = /\$([A-Za-z0-9_]*)$/.exec(before)
    if (r) return { type: 'ref', prefix: r[1]!, from: caret - r[0].length, to: caret + tail }
  } else {
    const b = /(?:^|[^A-Za-z0-9_\])$])\[([^\][]*)$/.exec(before)
    if (b) {
      const close = /^[^\][]*\]/.exec(source.slice(caret))
      return { type: 'field', prefix: b[1]!, from: caret - b[1]!.length - 1, to: caret + (close ? close[0].length : 0) }
    }
  }
  const id = /(?:^|[^A-Za-z0-9_$.\]"'])([A-Za-z_][A-Za-z0-9_]*)$/.exec(before)
  if (id) return { type: 'ident', prefix: id[1]!, from: caret - id[1]!.length, to: caret + tail }
  if (force && !/[A-Za-z0-9_$.\]"']$/.test(before)) return { type: 'ident', prefix: '', from: caret, to: caret }
  return null
}

export interface CompletionItem {
  key: string
  kind: 'ref' | 'field' | 'function'
  label: string
  /** Replaces source[from, to). */
  insert: string
  /** Caret after insertion, relative to `from` (default: end of `insert`). */
  caret?: number
  detail?: string
  /** Function group (math, logic, reduce, series) for grouped lists. */
  group?: ExprFunction['group']
  from: number
  to: number
}

export interface CompletionSources {
  functions: readonly ExprFunction[]
  /** Other queries of the widget ($ completion). */
  refs?: readonly { ref: string; summary: string }[]
  /** Fields of the input frames (row context). */
  fields?: readonly { value: string; label: string; type?: string }[]
  /** Fields per query ($A. completion). */
  refFields?: Readonly<Record<string, readonly { value: string; label: string }[]>>
}

const GROUP_ORDER: ExprFunction['group'][] = ['math', 'logic', 'reduce', 'series']
const MAX_ITEMS = 60
const starts = (text: string, prefix: string) => text.toLowerCase().startsWith(prefix.toLowerCase())
const contains = (text: string, part: string) => text.toLowerCase().includes(part.toLowerCase())

/** Suggestions for a completion context: refs, fields of a ref, fields (row context) and functions grouped by kind. */
export const completionItems = (c: Completion, sources: CompletionSources, source: string): CompletionItem[] => {
  const { from, to } = c
  if (c.type === 'ref') {
    return (sources.refs ?? []).filter((r) => starts(r.ref, c.prefix))
      .map((r) => ({ key: `ref:${r.ref}`, kind: 'ref' as const, label: `$${r.ref}`, insert: `$${r.ref}`, detail: r.summary, from, to }))
  }
  if (c.type === 'refField') {
    return (sources.refFields?.[c.ref] ?? []).filter((f) => contains(f.value, c.prefix) || contains(f.label, c.prefix)).slice(0, MAX_ITEMS).map((f) => {
      const plain = IDENT.test(f.value)
      // A name that is no identifier needs the bracket selector, replacing the dot too: $A["Sum(Price)"].
      return { key: `rf:${f.value}`, kind: 'field' as const, label: f.value, insert: plain ? f.value : `["${f.value.replace(/["\\]/g, '\\$&')}"]`,
        detail: f.label !== f.value ? f.label : undefined, from: plain ? from : from - 1, to }
    })
  }
  const fields = (sources.fields ?? [])
    .filter((f) => (c.type === 'field' ? contains(f.value, c.prefix) || contains(f.label, c.prefix) : starts(f.value, c.prefix) || starts(f.label, c.prefix)))
    .map((f) => ({ key: `f:${f.value}`, kind: 'field' as const, label: f.value, insert: fieldToken(f.value), detail: f.label !== f.value ? f.label : f.type, from, to }))
  if (c.type === 'field') return fields.slice(0, MAX_ITEMS)
  const call = source[to] === '('
  const fns = [...sources.functions].filter((f) => starts(f.name, c.prefix))
    .sort((a, b) => GROUP_ORDER.indexOf(a.group) - GROUP_ORDER.indexOf(b.group))
    .map((f) => ({
      key: `fn:${f.name}`, kind: 'function' as const, label: f.name, insert: call ? f.name : `${f.name}()`, caret: f.name.length + 1,
      detail: `${f.name}(${f.args})`, group: f.group, from, to,
    }))
  return [...fields, ...fns].slice(0, MAX_ITEMS)
}

/** The source after applying a completion, and the caret position. */
export const applyCompletion = (source: string, item: Pick<CompletionItem, 'insert' | 'caret' | 'from' | 'to'>): { value: string; caret: number } => ({
  value: source.slice(0, item.from) + item.insert + source.slice(item.to),
  caret: item.from + Math.min(item.caret ?? item.insert.length, item.insert.length),
})

/** Inserts `text` at the selection [start, end); `caret` relative to the inserted text (default: its end). */
export const insertAt = (source: string, start: number, end: number, text: string, caret = text.length): { value: string; caret: number } => ({
  value: source.slice(0, start) + text + source.slice(end),
  caret: start + caret,
})

/** A one-line description of a query: source and what it reads ("Sensor data · Line · Avg(Temperature)"). */
export const querySummary = (q: WidgetQuery, meta: MetaDocument | undefined): string => {
  if (q.source === 'expression') return q.expression.trim() ? `= ${q.expression.trim()}` : t('dashbuild.expr.empty')
  const source = t(`dashbuild.query.source.${q.source}`)
  const entity = 'entity' in q && q.entity ? findEntity(meta, q.entity) : undefined
  const caption = entity?.caption ?? ('entity' in q ? q.entity : undefined)
  const detail =
    q.source === 'telemetry' || q.source === 'objectSeries' ? q.series.map((s) => `${t(`dashbuild.fn.${s.fn}`)}(${s.field})`).join(', ')
      : q.source === 'latest' ? (q.series ?? []).join(', ')
        : q.source === 'entity' ? [q.groupBy, ...(q.aggregates ?? []).map((a) => (a.field ? `${a.fn}(${a.field})` : a.fn))].filter(Boolean).join(', ')
          : ''
  return [source, caption, detail].filter(Boolean).join(' · ')
}

/** The check context of an expression query: every ref of the widget, itself, and what the other expression queries read (cycles). */
export const expressionContext = (queries: readonly WidgetQuery[], self: string): ExprContext => {
  const dependencies: Record<string, string[]> = {}
  for (const q of queries) if (q.source === 'expression' && q.ref !== self) dependencies[q.ref] = referencedRefs(q.expression)
  return { kind: 'query', refs: queries.map((q) => q.ref), self, dependencies }
}

/** A new, empty expression query with the next free ref. */
export const newExpressionQuery = (queries: readonly WidgetQuery[]): ExpressionQuery => ({ ref: nextRef(queries), source: 'expression', expression: '' })

/** Hides the queries `refs` (the operands of an expression), keeping the others as they are. */
export const hideRefs = (queries: readonly WidgetQuery[], refs: readonly string[]): WidgetQuery[] =>
  queries.map((q) => (refs.includes(q.ref) && !q.hidden ? { ...q, hidden: true } : q))

/** Operands of `expression` that exist and are still shown (offer "show only the result"). */
export const visibleOperands = (queries: readonly WidgetQuery[], expression: string, self: string): string[] => {
  const refs = referencedRefs(expression)
  return queries.filter((q) => q.ref !== self && refs.includes(q.ref) && !q.hidden).map((q) => q.ref)
}
