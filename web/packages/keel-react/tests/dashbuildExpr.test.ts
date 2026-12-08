import { describe, expect, it, vi } from 'vitest'

// The engine is not needed by the editing helpers; mocked so these tests never depend on its state.
vi.mock('../src/dashboards/expr', () => ({
  FUNCTIONS: [],
  parseExpression: vi.fn(),
  checkExpression: vi.fn(() => null),
}))

import type { ExprFunction } from '../src/dashboards/expr'
import { compatibleKinds, widgetCatalog } from '../src/dashboards/builder/model/catalog'
import {
  applyCompletion, completionAt, completionItems, expressionContext, fieldToken, hideRefs, insertAt, newExpressionQuery, querySummary,
  referencedRefs, tokenize, visibleOperands,
} from '../src/dashboards/builder/model/expressions'
import { switchType } from '../src/dashboards/builder/model/switchType'
import { validateDoc } from '../src/dashboards/builder/model/validate'
import { emptyDoc } from '../src/dashboards/builder/model/docOps'
import type { DashboardWidget, WidgetQuery } from '../src/dashboards/model/doc'
import { fakeMeta, telemetry } from './dashbuildFixtures'

const fn = (name: string, group: ExprFunction['group'], args = 'x'): ExprFunction => ({ name, args, minArgs: 1, maxArgs: 1, group })
const FUNCS = [fn('avg', 'reduce'), fn('abs', 'math'), fn('if', 'logic', 'cond, a, b'), fn('delta', 'series'), fn('round', 'math', 'x, digits?')]

const A: WidgetQuery = { ref: 'A', source: 'telemetry', entity: 'Demo.Reading', series: [{ field: 'Temperature', fn: 'avg' }] }
const B: WidgetQuery = { ref: 'B', source: 'telemetry', entity: 'Demo.Reading', series: [{ field: 'Pressure', fn: 'max' }], hidden: true }
const C: WidgetQuery = { ref: 'C', source: 'expression', expression: '$A / $B * 100' }

describe('expression tokenizer', () => {
  it('covers every character and classifies tokens', () => {
    const src = 'round($A.count / $B["Sum(Price)"], 2) >= 1e3 and not "x" # '
    const tokens = tokenize(src)
    expect(tokens.map((t) => t.text).join('')).toBe(src)
    const kinds = tokens.filter((t) => t.kind !== 'ws').map((t) => [t.kind, t.text])
    expect(kinds).toEqual([
      ['function', 'round'], ['punct', '('], ['ref', '$A.count'], ['operator', '/'], ['ref', '$B["Sum(Price)"]'], ['punct', ','], ['number', '2'],
      ['punct', ')'], ['operator', '>='], ['number', '1e3'], ['keyword', 'and'], ['keyword', 'not'], ['string', '"x"'], ['unknown', '#'],
    ])
  })
  it('reads bare names as fields in row context and tolerates half-typed text', () => {
    expect(tokenize('Price * [Sum(Price)]', 'row').filter((t) => t.kind === 'field').map((t) => t.text)).toEqual(['Price', '[Sum(Price)]'])
    expect(tokenize('Price', 'query')[0]!.kind).toBe('ident')
    expect(tokenize('$A["Sum(').map((t) => t.kind)).toEqual(['ref'])
    expect(tokenize('"open').map((t) => t.kind)).toEqual(['string'])
  })
  it('finds referenced refs and writes field tokens', () => {
    expect(referencedRefs('$A / $B + avg($A) - $C.x')).toEqual(['A', 'B', 'C'])
    expect(referencedRefs('"$A"')).toEqual([])
    expect(fieldToken('Price')).toBe('Price')
    expect(fieldToken('Sum(Price)')).toBe('[Sum(Price)]')
    expect(fieldToken('and')).toBe('[and]')
    expect(fieldToken('Line Speed')).toBe('[Line Speed]')
  })
})

describe('expression autocomplete', () => {
  it('detects the completion context at the caret', () => {
    expect(completionAt('$', 1, 'query')).toEqual({ type: 'ref', prefix: '', from: 0, to: 1 })
    expect(completionAt('1 + $B', 6, 'query')).toEqual({ type: 'ref', prefix: 'B', from: 4, to: 6 })
    expect(completionAt('$A.co', 5, 'query')).toEqual({ type: 'refField', ref: 'A', prefix: 'co', from: 3, to: 5 })
    expect(completionAt('ro', 2, 'query')).toEqual({ type: 'ident', prefix: 'ro', from: 0, to: 2 })
    expect(completionAt('roXY', 2, 'query')).toMatchObject({ prefix: 'ro', to: 4 })
    expect(completionAt('x * [Su', 7, 'row')).toEqual({ type: 'field', prefix: 'Su', from: 4, to: 7 })
    expect(completionAt('[Su] + 1', 3, 'row')).toEqual({ type: 'field', prefix: 'Su', from: 0, to: 4 })
    expect(completionAt('"ro', 3, 'query')).toBeNull()
    expect(completionAt('12', 2, 'query')).toBeNull()
    expect(completionAt('1 + ', 4, 'query')).toBeNull()
    expect(completionAt('1 + ', 4, 'query', true)).toEqual({ type: 'ident', prefix: '', from: 4, to: 4 })
  })
  it('suggests refs, ref fields, fields and grouped functions', () => {
    const sources = {
      functions: FUNCS,
      refs: [{ ref: 'A', summary: 'Sensor data · Reading' }, { ref: 'B', summary: 'x' }],
      fields: [{ value: 'Price', label: 'Price', type: 'number' }, { value: 'Sum(Price)', label: 'Total', type: 'number' }],
      refFields: { A: [{ value: 'count', label: 'Count' }, { value: 'Avg(Temperature)', label: 'Temperature' }] },
    }
    const refs = completionItems(completionAt('$', 1, 'query')!, sources, '$')
    expect(refs.map((i) => [i.label, i.detail])).toEqual([['$A', 'Sensor data · Reading'], ['$B', 'x']])
    const rf = completionItems(completionAt('$A.', 3, 'query')!, sources, '$A.')
    expect(applyCompletion('$A.', rf[0]!).value).toBe('$A.count')
    expect(applyCompletion('$A.', rf[1]!).value).toBe('$A["Avg(Temperature)"]')
    const fns = completionItems(completionAt('', 0, 'query', true)!, { ...sources, fields: undefined }, '')
    expect(fns.map((i) => i.group)).toEqual(['math', 'math', 'logic', 'reduce', 'series'])
    const a = completionItems(completionAt('a', 1, 'query')!, sources, 'a')
    expect(a.map((i) => i.label)).toEqual(['abs', 'avg'])
    expect(applyCompletion('a', a[0]!)).toEqual({ value: 'abs()', caret: 4 })
    expect(completionItems(completionAt('a(', 1, 'query')!, sources, 'a(')[0]!.insert).toBe('abs')
    const row = completionItems(completionAt('p', 1, 'row')!, sources, 'p')
    expect(row.map((i) => i.insert)).toEqual(['Price'])
    const bracket = completionItems(completionAt('[tot', 4, 'row')!, sources, '[tot')
    expect(applyCompletion('[tot', bracket[0]!).value).toBe('[Sum(Price)]')
    const t = completionItems(completionAt('Sum', 3, 'row')!, sources, 'Sum')
    expect(applyCompletion('Sum', t[0]!).value).toBe('[Sum(Price)]')
  })
  it('inserts snippets at the selection', () => {
    expect(insertAt('1 + x', 4, 5, 'abs(x)', 6)).toEqual({ value: '1 + abs(x)', caret: 10 })
  })
})

describe('expression queries', () => {
  it('builds the check context with cycle dependencies', () => {
    const queries = [A, B, C, { ref: 'D', source: 'expression' as const, expression: '$C + $D' }]
    expect(expressionContext(queries, 'D')).toEqual({ kind: 'query', refs: ['A', 'B', 'C', 'D'], self: 'D', dependencies: { C: ['A', 'B'] } })
  })
  it('adds expressions with the next ref and hides their operands', () => {
    expect(newExpressionQuery([A, B])).toEqual({ ref: 'C', source: 'expression', expression: '' })
    expect(visibleOperands([A, B, C], C.source === 'expression' ? C.expression : '', 'C')).toEqual(['A'])
    expect(hideRefs([A, B, C], ['A', 'B']).map((q) => !!q.hidden)).toEqual([true, true, false])
  })
  it('summarizes queries in one line', () => {
    expect(querySummary(A, fakeMeta([telemetry]))).toBe('Sensor data · Reading · Average(Temperature)')
    expect(querySummary(C, undefined)).toBe('= $A / $B * 100')
  })
  it('keeps expression queries when the visualization changes', () => {
    const catalog = widgetCatalog([])
    const widget: DashboardWidget = { type: 'timeseries', queries: [A, B, C], transformations: [{ kind: 'limit', count: 5 }] }
    expect(compatibleKinds(catalog, widget).map((e) => e.type)).toContain('stat')
    const stat = switchType(widget, catalog.find((e) => e.type === 'stat')!, fakeMeta([telemetry]))
    expect(stat.queries).toEqual([A, B, C])
    expect(stat.transformations).toEqual([{ kind: 'limit', count: 5 }])
    const pie = switchType(widget, catalog.find((e) => e.type === 'pie')!, fakeMeta([telemetry]))
    expect(pie.queries?.map((q) => [q.ref, q.source])).toEqual([['A', 'entity'], ['C', 'expression']])
  })
  it('validates expression queries and transformations in documents', () => {
    const doc = { ...emptyDoc('x'), elements: { w: { type: 'stat', queries: [A, C], transformations: [{ kind: 'limit', count: 1 }] } } }
    expect(validateDoc(doc).ok).toBe(true)
    const bad = { ...doc, elements: { w: { type: 'stat', queries: [{ ref: 'C', source: 'expression' }], transformations: [{ kind: 'nope' }] } } }
    const result = validateDoc(bad)
    expect(result.ok ? [] : result.problems).toEqual([
      { path: 'elements.w.transformations[0].kind', code: 'enum' },
      { path: 'elements.w.queries[0].expression', code: 'required' },
    ])
  })
})
