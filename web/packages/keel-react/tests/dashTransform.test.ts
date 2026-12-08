import { describe, expect, it } from 'vitest'
import type { Transformation } from '../src/dashboards/model/doc'
import type { DataFrame, FrameField, QueryResult } from '../src/dashboards/model/wire'
import { TRANSFORMATION_KINDS, applyTransformations, fieldChoices, transformSteps } from '../src/dashboards/transform'

const str = (name: string, values: (string | null)[], extra: Partial<FrameField> = {}): FrameField => ({ name, type: 'string', values, ...extra })
const num = (name: string, values: (number | null)[], extra: Partial<FrameField> = {}): FrameField => ({ name, type: 'number', values, ...extra })
const time = (values: number[]): FrameField => ({ name: 'time', type: 'time', values })
const ok = (ref: string, ...fields: FrameField[]): QueryResult => ({ widget: 'w', ref, status: 'ok', frame: { fields } })
const frame = (results: QueryResult[], i = 0): DataFrame => {
  const r = results[i]!
  if (r.status !== 'ok') throw new Error(r.status)
  return r.frame
}
const run = (results: QueryResult[], ...transformations: Transformation[]) => applyTransformations(transformations, results)
const cols = (f: DataFrame) => Object.fromEntries(f.fields.map((x) => [x.name, x.values]))

const orders = () => ok('A',
  str('Region', ['North', 'South', 'North', 'East']),
  str('Product', ['Pump', 'Pump', 'Valve', 'Valve']),
  num('Price', [10, 20, null, 5], { caption: 'Unit price', unit: 'EUR' }),
  num('Quantity', [2, 1, 3, 4]))

describe('transformations', () => {
  it('lists the nine kinds', () => {
    expect(TRANSFORMATION_KINDS).toHaveLength(9)
  })

  it('calculateField adds a number field (booleans as 1/0), strings when the values are text, replace keeps labels only', () => {
    const r = run([orders()], { kind: 'calculateField', expression: '[Unit price] * Quantity', alias: 'Total', unit: 'EUR' })
    expect(frame(r.results).fields.at(-1)).toEqual({ name: 'Total', type: 'number', unit: 'EUR', values: [20, 20, null, 20] })
    const b = run([orders()], { kind: 'calculateField', expression: 'Quantity > 2', alias: 'Big' })
    expect(cols(frame(b.results)).Big).toEqual([0, 0, 1, 1])
    const s = run([orders()], { kind: 'calculateField', expression: "Region + '/' + Product", alias: 'Key', replace: true })
    expect(frame(s.results).fields.map((f) => [f.name, f.type])).toEqual([['Region', 'string'], ['Product', 'string'], ['Key', 'string']])
    expect(cols(frame(s.results)).Key).toEqual(['North/Pump', 'South/Pump', 'North/Valve', 'East/Valve'])
  })

  it('reports and skips failing transformations, skips disabled ones silently', () => {
    const r = run([orders()],
      { kind: 'calculateField', expression: 'Price *', alias: 'X' },
      { kind: 'calculateField', expression: 'Nope * 2', alias: 'Y' },
      { kind: 'sortBy', field: 'Missing' },
      { kind: 'limit', count: 1, disabled: true })
    expect(r.issues.map((i) => i.index)).toEqual([0, 1, 2])
    expect(r.issues[0]!.message).toContain('Invalid expression')
    expect(r.issues[1]!.message).toContain('Nope')
    expect(frame(r.results)).toEqual(frame([orders()]))
  })

  it('filterRows keeps the rows where the expression is true', () => {
    const r = run([orders()], { kind: 'filterRows', expression: "Quantity >= 2 and Region != 'East'" })
    expect(cols(frame(r.results)).Region).toEqual(['North', 'North'])
    expect(cols(frame(r.results)).Price).toEqual([10, null])
  })

  it('organize excludes, renames and orders fields', () => {
    const r = run([orders()], { kind: 'organize', exclude: ['Product'], rename: { Quantity: { en: 'Qty' } }, order: ['Quantity', 'Unit price'] })
    expect(frame(r.results).fields.map((f) => [f.name, f.caption])).toEqual([['Quantity', 'Qty'], ['Price', 'Unit price'], ['Region', undefined]])
  })

  it('sortBy sorts numbers numerically, strings by locale, nulls last; limit keeps the first rows', () => {
    const asc = run([orders()], { kind: 'sortBy', field: 'Price' })
    expect(cols(frame(asc.results)).Price).toEqual([5, 10, 20, null])
    const desc = run([orders()], { kind: 'sortBy', field: 'Price', desc: true }, { kind: 'limit', count: 2 })
    expect(cols(frame(desc.results)).Price).toEqual([20, 10])
    const byName = run([orders()], { kind: 'sortBy', field: 'Region' })
    expect(cols(frame(byName.results)).Region).toEqual(['East', 'North', 'North', 'South'])
  })

  it('groupBy aggregates with server-style names', () => {
    const r = run([orders()], { kind: 'groupBy', by: ['Region'], aggregates: [{ field: 'Price', fn: 'sum' }, { field: '', fn: 'count' }, { field: 'Quantity', fn: 'avg' }] })
    const f = frame(r.results)
    expect(f.fields.map((x) => x.name)).toEqual(['Region', 'Sum(Price)', 'Count', 'Avg(Quantity)'])
    expect(cols(f)).toEqual({ 'Region': ['North', 'South', 'East'], 'Sum(Price)': [10, 20, 5], 'Count': [2, 1, 1], 'Avg(Quantity)': [2.5, 1, 4] })
    expect(f.fields[1]).toMatchObject({ caption: 'Sum(Unit price)', unit: 'EUR' })
  })

  it('pivot builds a row x column matrix and reports dropped columns', () => {
    const r = run([orders()], { kind: 'pivot', row: 'Region', column: 'Product', value: 'Quantity' })
    expect(cols(frame(r.results))).toEqual({ Region: ['North', 'South', 'East'], Pump: [2, 1, null], Valve: [3, null, 4] })
    const many = ok('A', str('R', Array.from({ length: 250 }, () => 'x')), num('C', Array.from({ length: 250 }, (_, i) => i)), num('V', Array.from({ length: 250 }, () => 1)))
    const p = run([many], { kind: 'pivot', row: 'R', column: 'C', value: 'V', fn: 'count' })
    expect(frame(p.results).fields).toHaveLength(201)
    expect(p.issues).toHaveLength(1)
  })

  it('join merges frames on time (outer by default, inner on request) with suffixed duplicate names', () => {
    const a = ok('A', time([1, 2]), num('Value', [1, 2], { unit: 'C' }))
    const b = ok('B', time([2, 3]), num('Value', [20, 30], { series: 'L2' }))
    const forbidden: QueryResult = { widget: 'w', ref: 'X', status: 'forbidden' }
    const outer = run([a, forbidden, b], { kind: 'join' })
    expect(outer.results.map((r) => [r.ref, r.status])).toEqual([['A', 'ok'], ['X', 'forbidden']])
    expect(frame(outer.results).fields.map((f) => [f.name, f.values, f.unit, f.series])).toEqual([
      ['time', [1, 2, 3], undefined, undefined], ['Value', [1, 2, null], 'C', undefined], ['Value (B)', [null, 20, 30], undefined, 'L2'],
    ])
    const inner = run([a, b], { kind: 'join', mode: 'inner' })
    expect(cols(frame(inner.results))).toEqual({ 'time': [2], 'Value': [2], 'Value (B)': [20] })
    const byField = run([ok('A', str('K', ['a', 'b']), num('X', [1, 2])), ok('B', str('K', ['b']), num('Y', [5]))], { kind: 'join', on: 'K' })
    expect(cols(frame(byField.results))).toEqual({ K: ['a', 'b'], X: [1, 2], Y: [null, 5] })
    expect(run([ok('A', num('X', [1])), ok('B', num('Y', [1]))], { kind: 'join' }).issues).toHaveLength(1)
  })

  it('reduce turns every series into a row of calcs and validates calc names', () => {
    const a = ok('A', time([1, 2, 3]), num('V', [1, null, 4], { series: 'L1' }), num('V', [2, 2, 2], { series: 'L2' }))
    const r = run([a], { kind: 'reduce', calcs: ['mean', 'max', 'lastNotNull'] })
    expect(cols(frame(r.results))).toEqual({ Field: ['V · L1', 'V · L2'], mean: [2.5, 2], max: [4, 2], lastNotNull: [4, 2] })
    expect(run([a], { kind: 'reduce', calcs: ['bogus'] }).issues[0]!.message).toContain('bogus')
  })

  it('restricts a transformation to one ref', () => {
    const r = run([ok('A', num('X', [1, 2, 3])), ok('B', num('X', [1, 2, 3]))], { kind: 'limit', count: 1, ref: 'B' })
    expect([cols(frame(r.results, 0)).X, cols(frame(r.results, 1)).X]).toEqual([[1, 2, 3], [1]])
  })

  it('transformSteps exposes every step; fieldChoices lists names and labels', () => {
    const steps = transformSteps([{ kind: 'limit', count: 2 }, { kind: 'sortBy', field: 'Nope', disabled: true }, { kind: 'sortBy', field: 'Nope' }], [orders()])
    expect(steps.map((s) => [s.index, s.skipped, !!s.issue])).toEqual([[0, false, false], [1, true, false], [2, false, true]])
    expect(steps[1]!.input).toBe(steps[0]!.output)
    expect(fieldChoices([orders(), ok('B', num('Price', [1]))]).map((c) => c.label)).toEqual(['Region', 'Product', 'Unit price', 'Quantity'])
  })
})
