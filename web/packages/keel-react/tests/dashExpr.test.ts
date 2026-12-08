import { describe, expect, it } from 'vitest'
import { FUNCTIONS, checkExpression, evaluateExpressions, evaluateRows, parseExpression, type ExprContext } from '../src/dashboards/expr'
import type { DashboardWidget, WidgetQuery } from '../src/dashboards/model/doc'
import type { DataFrame, FrameField, QueryResult } from '../src/dashboards/model/wire'
import vectors from './fixtures/dashboard-expressions.json'

type Cell = number | string | boolean | null

const frameOf = (fields: Record<string, Cell[]>): DataFrame => ({
  fields: Object.entries(fields).map(([name, values]) => ({
    name,
    type: values.some((v) => typeof v === 'string') ? 'string' : values.some((v) => typeof v === 'boolean') ? 'boolean' : 'number',
    values,
  })),
})

describe('shared vectors: check', () => {
  for (const v of vectors.check) {
    it(`${JSON.stringify(v.source)} in ${v.context.kind} context`, () => {
      const error = checkExpression(v.source, v.context as ExprContext)
      if (v.error === null) expect(error).toBeNull()
      else {
        expect(error, `expected ${v.error.code}`).not.toBeNull()
        expect({ code: error!.code, at: error!.at }).toEqual(v.error)
        expect(error!.message).not.toContain('dashexpr.')
      }
    })
  }
})

describe('shared vectors: rows', () => {
  for (const v of vectors.rows) {
    it(JSON.stringify(v.source), () => {
      const r = evaluateRows(v.source, frameOf(v.fields as unknown as Record<string, Cell[]>))
      expect(r).toEqual({ values: v.expect })
    })
  }
})

describe('parser', () => {
  it('builds the AST with offsets and collects refs, fields and functions', () => {
    const p = parseExpression('round($A.count / $B["Sum(Price)"], 2) + $A')
    if ('error' in p) throw new Error(p.error.message)
    expect(p.info).toEqual({ refs: ['A', 'B'], fields: [], functions: ['round'] })
    expect(p.ast).toMatchObject({ kind: 'binary', op: '+', at: 38, left: { kind: 'call', name: 'round', at: 0, length: 5 }, right: { kind: 'ref', ref: 'A', at: 40 } })
    const call = (p.ast as { left: { args: unknown[] } }).left.args[0]
    expect(call).toMatchObject({ left: { kind: 'ref', ref: 'A', field: 'count' }, right: { kind: 'ref', ref: 'B', field: 'Sum(Price)' } })
  })

  it('limits length and nesting', () => {
    expect(checkExpression('1'.repeat(1025), { kind: 'row' })).toMatchObject({ code: 'tooLong', at: 1024 })
    expect(checkExpression('1'.repeat(1024), { kind: 'row' })).toBeNull()
    expect(checkExpression(`${'('.repeat(64)}1${')'.repeat(64)}`, { kind: 'row' })).toBeNull()
    expect(checkExpression(`${'('.repeat(65)}1${')'.repeat(65)}`, { kind: 'row' })).toMatchObject({ code: 'tooDeep', at: 64 })
  })

  it('reports syntax details: unknown escapes, unterminated selectors, operators without operands', () => {
    expect(checkExpression("'a\\q'", { kind: 'row' })).toMatchObject({ code: 'syntax', at: 2 })
    expect(checkExpression('$A[Price]', { kind: 'query', refs: ['A'] })).toMatchObject({ code: 'syntax', at: 2 })
    expect(checkExpression('a = 1', { kind: 'row' })).toMatchObject({ code: 'syntax', at: 2 })
    expect(checkExpression('a & b', { kind: 'row' })).toMatchObject({ code: 'syntax', at: 2 })
    expect(checkExpression('max(1,)', { kind: 'row' })).toMatchObject({ code: 'syntax', at: 6 })
  })

  // Choices the shared vectors don't pin down, agreed with the server checker (Keel.Runtime Dashboards/Expressions).
  it('matches the server on the leftmost error, check order, self refs, depth, EOF and selector rules', () => {
    const q = (refs: string[], self?: string): ExprContext => ({ kind: 'query', refs, ...(self ? { self } : {}) })
    // 1. lazy tokenizing: the leftmost error wins
    expect(checkExpression("$A + + 'open", q(['A']))).toMatchObject({ code: 'syntax', at: 5 })
    // 2. the whole expression parses first; then checks left to right, a call before its arguments
    expect(checkExpression('foo(1', q([]))).toMatchObject({ code: 'syntax', at: 5 })
    expect(checkExpression('foo($Z)', q([]))).toMatchObject({ code: 'unknownFunction', at: 0 })
    expect(checkExpression('$Z + foo(1)', q([]))).toMatchObject({ code: 'unknownRef', at: 0 })
    // 3. a reference to self is a cycle even when self is missing from refs
    expect(checkExpression('$X * 2', q(['A'], 'X'))).toMatchObject({ code: 'cycle', at: 0 })
    expect(checkExpression('$Y * 2', q(['A'], 'X'))).toMatchObject({ code: 'unknownRef', at: 0 })
    // 4. depth: ( , call ( , unary -, not / !, ^ each add one level; the 65th level is reported at its token
    expect(checkExpression(`${'-'.repeat(64)}1`, { kind: 'row' })).toBeNull()
    expect(checkExpression(`${'-'.repeat(65)}1`, { kind: 'row' })).toMatchObject({ code: 'tooDeep', at: 64 })
    expect(checkExpression(`${'abs('.repeat(65)}1${')'.repeat(65)}`, { kind: 'row' })).toMatchObject({ code: 'tooDeep', at: 64 * 4 + 3 })
    expect(checkExpression(`${'!'.repeat(32)}${'not '.repeat(33)}x`, { kind: 'row' })).toMatchObject({ code: 'tooDeep', at: 32 + 32 * 4 })
    expect(checkExpression(`2${'^2'.repeat(65)}`, { kind: 'row' })).toMatchObject({ code: 'tooDeep', at: 1 + 64 * 2 })
    expect(checkExpression(`1${'+1'.repeat(400)}`, { kind: 'row' })).toBeNull()
    // 5. EOF errors at source.length, trailing spaces included
    expect(checkExpression('a +  ', { kind: 'row' })).toMatchObject({ code: 'syntax', at: 5 })
    // 6. unterminated string at its quote, unknown escape at the backslash, empty [] at the bracket
    expect(checkExpression('1 + "abc', { kind: 'row' })).toMatchObject({ code: 'syntax', at: 4 })
    expect(checkExpression("'a\\x'", { kind: 'row' })).toMatchObject({ code: 'syntax', at: 2 })
    expect(checkExpression('[] + 1', { kind: 'row' })).toMatchObject({ code: 'syntax', at: 0 })
    // 7. the field selector touches the ref
    expect(checkExpression('$A.f + $A["g"]', q(['A']))).toBeNull()
    expect(checkExpression('$A . x', q(['A']))).toMatchObject({ code: 'syntax', at: 3 })
    // 8. "1." and "1e" are the number 1 and a stray token
    expect(checkExpression('1.', { kind: 'row' })).toMatchObject({ code: 'syntax', at: 1 })
    expect(checkExpression('1e', { kind: 'row' })).toMatchObject({ code: 'syntax', at: 1 })
  })

  it('catalogs every function once, lowercase', () => {
    const names = FUNCTIONS.map((f) => f.name)
    expect(new Set(names).size).toBe(names.length)
    expect(names.every((n) => n === n.toLowerCase())).toBe(true)
    expect(names).toEqual(expect.arrayContaining(['abs', 'round', 'clamp', 'if', 'coalesce', 'isnull', 'median', 'movingavg', 'rate']))
  })

  it('evaluates rate over the frame time field (null without one)', () => {
    const frame: DataFrame = { fields: [{ name: 'time', type: 'time', values: [0, 2000, 4000] }, { name: 'C', type: 'number', values: [0, 10, 30] }] }
    expect(evaluateRows('rate(C)', frame)).toEqual({ values: [null, 5, 10] })
    expect(evaluateRows('rate(C)', frameOf({ C: [0, 10] }))).toEqual({ values: [null, null] })
    expect(evaluateRows('Missing + 1', frameOf({ C: [1] }))).toEqual({ missingField: 'Missing' })
    expect(evaluateRows('round(-1.25, 1)', frameOf({ C: [1] }))).toEqual({ values: [-1.3] })
  })
})

// ---- query context -------------------------------------------------------------------------------------------------------

const timeField = (times: number[]): FrameField => ({ name: 'time', type: 'time', values: times })
const num = (name: string, values: (number | null)[], extra: Partial<FrameField> = {}): FrameField => ({ name, type: 'number', values, ...extra })
const ok = (ref: string, fields: FrameField[]): QueryResult => ({ widget: 'w', ref, status: 'ok', frame: { fields } })
const exprQ = (ref: string, expression: string, extra: Partial<WidgetQuery> = {}): WidgetQuery => ({ ref, source: 'expression', expression, ...extra } as WidgetQuery)
const dataQ = (ref: string, hidden = true): WidgetQuery => ({ ref, source: 'entity', entity: 'Demo.Order', hidden } as WidgetQuery)
const widgetOf = (...queries: WidgetQuery[]): DashboardWidget => ({ type: 'timeseries', queries } as DashboardWidget)
const resultOf = (results: QueryResult[], ref: string) => {
  const r = results.find((x) => x.ref === ref)
  if (!r) throw new Error(`no result ${ref}`)
  return r
}
const frameOfRef = (results: QueryResult[], ref: string): DataFrame => {
  const r = resultOf(results, ref)
  if (r.status !== 'ok') throw new Error(`${ref}: ${r.status} ${r.status === 'error' ? r.message : ''}`)
  return r.frame
}

describe('expression queries', () => {
  it('pairs two selected fields of one split query by series (max − min per machine)', () => {
    const split = (name: string, series: string, values: number[]): FrameField => ({ name, type: 'number', series, values })
    const a = ok('A', [timeField([1, 2]), split('Max(Value)', 'm1', [10, 12]), split('Min(Value)', 'm1', [4, 5]),
      split('Max(Value)', 'm2', [20, 22]), split('Min(Value)', 'm2', [15, 20])])
    const f = frameOfRef(evaluateExpressions(widgetOf(dataQ('A'), exprQ('B', '$A["Max(Value)"] - $A["Min(Value)"]')), [a]), 'B')
    expect(f.fields.slice(1).map((x) => [x.series, x.values])).toEqual([['m1', [6, 7]], ['m2', [5, 2]]])
  })

  it('divides time series point by point and names the result', () => {
    const results = [ok('A', [timeField([1, 2, 3]), num('Good', [5, 6, 9])]), ok('B', [timeField([1, 2, 3]), num('Total', [10, 12, 0])])]
    const out = evaluateExpressions(widgetOf(dataQ('A'), dataQ('B'), exprQ('C', '$A / $B * 100', { name: { en: 'Yield' }, unit: 'percent' })), results)
    expect(out.map((r) => r.ref)).toEqual(['A', 'B', 'C'])
    expect(frameOfRef(out, 'C')).toEqual({ fields: [timeField([1, 2, 3]), { name: 'C', type: 'number', caption: 'Yield', unit: 'percent', values: [50, 50, null] }] })
  })

  it('inner-joins different time indexes and broadcasts a single series to every series of the other side', () => {
    const a = ok('A', [timeField([1, 2, 3]), num('V', [1, 2, 3], { series: 'L1' }), num('V', [10, 20, 30], { series: 'L2' })])
    const b = ok('B', [timeField([2, 3, 4]), num('Total', [2, 4, 8])])
    const out = evaluateExpressions(widgetOf(dataQ('A'), dataQ('B'), exprQ('C', '$A / $B')), [a, b])
    const f = frameOfRef(out, 'C')
    expect(f.fields[0]!.values).toEqual([2, 3])
    expect(f.fields.slice(1).map((x) => [x.series, x.caption, x.values])).toEqual([['L1', 'C · L1', [1, 0.75]], ['L2', 'C · L2', [10, 7.5]]])
  })

  it('pairs multi-series sets by label and drops unmatched labels', () => {
    const a = ok('A', [timeField([1, 2]), num('V', [1, 2], { series: 'L1' }), num('V', [3, 4], { series: 'L2' }), num('V', [5, 6], { series: 'L3' })])
    const b = ok('B', [timeField([1, 2]), num('W', [10, 10], { series: 'L2' }), num('W', [100, 100], { series: 'L1' })])
    const f = frameOfRef(evaluateExpressions(widgetOf(dataQ('A'), dataQ('B'), exprQ('C', '$A + $B')), [a, b]), 'C')
    expect(f.fields.slice(1).map((x) => [x.series, x.values])).toEqual([['L1', [101, 102]], ['L2', [13, 14]]])
  })

  it('joins group frames by category and selects fields by name or label', () => {
    const a = ok('A', [{ name: 'Region', type: 'string', caption: 'Region', values: ['North', 'South', 'East'] }, num('count', [4, 2, 1]), num('Sum(Price)', [40, 10, 5])])
    const b = ok('B', [{ name: 'Region', type: 'string', values: ['South', 'North'] }, num('count', [1, 2])])
    const out = evaluateExpressions(widgetOf(dataQ('A'), dataQ('B'), exprQ('C', '$A["Sum(Price)"] / $B.count')), [a, b])
    expect(frameOfRef(out, 'C')).toEqual({ fields: [{ name: 'Region', type: 'string', caption: 'Region', values: ['North', 'South'] }, { name: 'C', type: 'number', values: [20, 10] }] })
  })

  it('reduces series to scalars per label and broadcasts scalars over series', () => {
    const a = ok('A', [timeField([1, 2, 3]), num('V', [1, 2, 6], { series: 'L1' }), num('V', [4, 4, 4], { series: 'L2' })])
    const avg = frameOfRef(evaluateExpressions(widgetOf(dataQ('A'), exprQ('C', 'avg($A) * 2')), [a]), 'C')
    expect(avg).toEqual({ fields: [
      { name: 'C', type: 'number', caption: 'C · L1', series: 'L1', values: [6] },
      { name: 'C', type: 'number', caption: 'C · L2', series: 'L2', values: [8] },
    ] })
    const share = frameOfRef(evaluateExpressions(widgetOf(dataQ('A'), exprQ('C', '$A / sum($A)')), [a]), 'C')
    expect(share.fields.slice(1).map((x) => x.values)).toEqual([[1 / 9, 2 / 9, 6 / 9], [1 / 3, 1 / 3, 1 / 3]])
    const totals = ok('T', [num('count', [8])])
    const scaled = frameOfRef(evaluateExpressions(widgetOf(dataQ('T'), exprQ('C', '$T * 2 > 10')), [totals]), 'C')
    expect(scaled).toEqual({ fields: [{ name: 'C', type: 'number', values: [1] }] })
    const constant = frameOfRef(evaluateExpressions(widgetOf(exprQ('C', '2 ^ 10')), []), 'C')
    expect(constant.fields[0]!.values).toEqual([1024])
  })

  it('evaluates expression queries in dependency order and rejects cycles', () => {
    const a = ok('A', [timeField([1, 2]), num('V', [1, 2])])
    const w = widgetOf(exprQ('C', '$B * 10'), dataQ('A'), exprQ('B', '$A + 1'))
    expect(frameOfRef(evaluateExpressions(w, [a]), 'C').fields[1]!.values).toEqual([20, 30])
    const cyc = evaluateExpressions(widgetOf(exprQ('B', '$C + 1'), exprQ('C', '$B + 1')), [])
    expect(resultOf(cyc, 'B')).toMatchObject({ status: 'error', code: 'expression' })
    expect(resultOf(cyc, 'C')).toMatchObject({ status: 'error', code: 'expression' })
  })

  it('propagates forbidden and failing operands, reports parse errors', () => {
    const forbidden: QueryResult = { widget: 'w', ref: 'A', status: 'forbidden' }
    const failed: QueryResult = { widget: 'w', ref: 'B', status: 'error', code: 'timeout', message: 'Timed out' }
    const out = evaluateExpressions(widgetOf(dataQ('A'), dataQ('B'), exprQ('C', '$A + 1'), exprQ('D', '$B + 1'), exprQ('E', '$C * 2'), exprQ('F', '$A +')), [forbidden, failed])
    expect(resultOf(out, 'C')).toEqual({ widget: 'w', ref: 'C', status: 'forbidden' })
    expect(resultOf(out, 'E')).toEqual({ widget: 'w', ref: 'E', status: 'forbidden' })
    const d = resultOf(out, 'D')
    expect(d).toMatchObject({ status: 'error', code: 'expression' })
    expect(d.status === 'error' && d.message).toContain('B')
    expect(d.status === 'error' && d.message).toContain('Timed out')
    expect(resultOf(out, 'F')).toMatchObject({ status: 'error', code: 'expression', message: 'The expression ends too early' })
    const missing = evaluateExpressions(widgetOf(dataQ('A'), exprQ('C', '$A.nope')), [ok('A', [num('count', [1])])])
    expect(resultOf(missing, 'C')).toMatchObject({ status: 'error', message: expect.stringContaining('nope') })
  })

  it('returns the results untouched when the widget has no expression query', () => {
    const results = [ok('A', [num('count', [1])])]
    expect(evaluateExpressions(widgetOf(dataQ('A')), results)).toBe(results)
  })

  it('evaluates 4 series x 10 000 points fast', () => {
    const n = 10_000
    const times = Array.from({ length: n }, (_, i) => i * 1000)
    const series = (base: number) => ['L1', 'L2', 'L3', 'L4'].map((s, k) => num('V', times.map((_, i) => base + k + (i % 100)), { series: s }))
    const a = ok('A', [timeField(times), ...series(1)])
    const b = ok('B', [timeField([...times]), ...series(2)])
    const w = widgetOf(dataQ('A'), dataQ('B'), exprQ('C', 'round(($A - $B) / $B * 100, 2) + movingavg($A, 5)'))
    evaluateExpressions(w, [a, b])
    const started = performance.now()
    const out = evaluateExpressions(w, [ok('A', [...frameOfRef([a], 'A').fields]), b])
    const elapsed = performance.now() - started
    expect(frameOfRef(out, 'C').fields).toHaveLength(5)
    expect(elapsed).toBeLessThan(250)
  })
})
