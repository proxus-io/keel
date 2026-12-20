import { describe, expect, it, vi } from 'vitest'

// The engine (expressions, transformations, pipeline) is mocked: these tests cover the editor's own model.
vi.mock('../src/dashboards/expr', () => ({ FUNCTIONS: [], parseExpression: vi.fn(), checkExpression: vi.fn(() => null) }))
vi.mock('../src/dashboards/transform', () => ({
  TRANSFORMATION_KINDS: ['calculateField', 'filterRows', 'organize', 'sortBy', 'limit', 'groupBy', 'join', 'reduce', 'pivot'],
  fieldChoices: vi.fn(() => []),
  applyTransformations: vi.fn(),
  transformSteps: vi.fn((list: unknown[], results: unknown[]) => list.map((_, index) => ({ index, input: results, output: results, skipped: false }))),
}))
vi.mock('../src/dashboards/data/pipeline', () => ({
  processResults: vi.fn((w: { queries?: { ref: string; hidden?: boolean }[] }, results: { ref: string }[]) =>
    ({ results: results.filter((r) => !w.queries?.find((q) => q.ref === r.ref)?.hidden), issues: [] })),
}))

import {
  addTransformation, calcLabel, defaultTransformation, duplicateTransformation, hasRef, indexesAfterInsert, indexesAfterMove, indexesAfterRemove,
  MAX_TRANSFORMATIONS, moveTransformation, removeTransformation, toggleIndex, toggleTransformation, transformationSummary, uniqueName,
  updateTransformation, withTransformations, type FieldChoice,
} from '../src/dashboards/builder/model/transformations'
import { organizeRows } from '../src/dashboards/builder/panel/transform/OrganizeEditor'
import { debugCell } from '../src/dashboards/builder/panel/transform/StepDebug'
import { previewData } from '../src/dashboards/builder/panel/usePreviewResults'
import type { Transformation } from '../src/dashboards/model/doc'
import type { QueryResult } from '../src/dashboards/model/wire'
import { transformSteps } from '../src/dashboards/transform'

const fields: FieldChoice[] = [
  { value: 'time', label: 'time', type: 'time' },
  { value: 'Line', label: 'Line', type: 'string' },
  { value: 'Shift', label: 'Shift', type: 'string' },
  { value: 'Avg(Temperature)', label: 'Temperature', type: 'number' },
]

const limit = (count: number): Transformation => ({ kind: 'limit', count })

describe('transformation list operations', () => {
  it('adds, updates, removes, moves and duplicates', () => {
    let list = addTransformation([], limit(1))
    list = addTransformation(list, limit(2))
    list = addTransformation(list, limit(3))
    expect(list.map((x) => (x as { count: number }).count)).toEqual([1, 2, 3])
    expect(moveTransformation(list, 0, 2).map((x) => (x as { count: number }).count)).toEqual([2, 3, 1])
    expect(moveTransformation(list, 2, 0).map((x) => (x as { count: number }).count)).toEqual([3, 1, 2])
    expect(moveTransformation(list, 1, 9).map((x) => (x as { count: number }).count)).toEqual([1, 3, 2])
    expect(moveTransformation(list, 5, 0)).toEqual(list)
    expect(removeTransformation(list, 1).map((x) => (x as { count: number }).count)).toEqual([1, 3])
    const dup = duplicateTransformation(list, 0)
    expect(dup.map((x) => (x as { count: number }).count)).toEqual([1, 1, 2, 3])
    expect(dup[1]).not.toBe(dup[0])
    expect(updateTransformation(list, 1, limit(9))[1]).toEqual(limit(9))
  })
  it('caps the list at the document maximum', () => {
    const full = Array.from({ length: MAX_TRANSFORMATIONS }, (_, i) => limit(i + 1))
    expect(addTransformation(full, limit(99))).toHaveLength(MAX_TRANSFORMATIONS)
    expect(duplicateTransformation(full, 0)).toHaveLength(MAX_TRANSFORMATIONS)
  })
  it('toggles enabled without leaving disabled: false behind', () => {
    const off = toggleTransformation([limit(1)], 0)
    expect(off[0]).toEqual({ kind: 'limit', count: 1, disabled: true })
    expect(toggleTransformation(off, 0)[0]).toEqual(limit(1))
  })
  it('omits an empty list from the widget', () => {
    expect(withTransformations({ type: 'stat', transformations: [limit(1)] }, [])).toEqual({ type: 'stat' })
    expect(withTransformations({ type: 'stat' }, [limit(1)])).toEqual({ type: 'stat', transformations: [limit(1)] })
  })
  it('keeps open / debug cards on the moved items', () => {
    expect(indexesAfterMove([0, 2], 0, 2)).toEqual([2, 1])
    expect(indexesAfterMove([1], 2, 0)).toEqual([2])
    expect(indexesAfterRemove([0, 1, 3], 1)).toEqual([0, 2])
    expect(indexesAfterInsert([0, 1, 3], 1)).toEqual([0, 2, 4])
    expect(toggleIndex([1], 1)).toEqual([])
    expect(toggleIndex([], 1)).toEqual([1])
  })
})

describe('default transformations', () => {
  it('presets each kind from the input fields', () => {
    expect(defaultTransformation('calculateField', [...fields, { value: 'Result', label: 'Result', type: 'number' }])).toEqual({ kind: 'calculateField', expression: '', alias: 'Result 2' })
    expect(defaultTransformation('sortBy', fields)).toEqual({ kind: 'sortBy', field: 'Avg(Temperature)', desc: true })
    expect(defaultTransformation('groupBy', fields)).toEqual({ kind: 'groupBy', by: ['Line'], aggregates: [{ field: 'Avg(Temperature)', fn: 'sum' }] })
    expect(defaultTransformation('pivot', fields)).toEqual({ kind: 'pivot', row: 'Line', column: 'Shift', value: 'Avg(Temperature)', fn: 'sum' })
    expect(defaultTransformation('limit')).toEqual({ kind: 'limit', count: 10 })
    expect(defaultTransformation('join')).toEqual({ kind: 'join', mode: 'outer' })
    expect(defaultTransformation('reduce')).toMatchObject({ kind: 'reduce' })
    expect(defaultTransformation('sortBy')).toEqual({ kind: 'sortBy', field: '', desc: true })
    expect(uniqueName('x', ['x', 'x 2'])).toBe('x 3')
    expect(hasRef('join')).toBe(false)
    expect(hasRef('pivot')).toBe(true)
  })
})

describe('transformation summaries', () => {
  it('describes the settings in one line', () => {
    expect(transformationSummary({ kind: 'calculateField', expression: 'a  *\n b', alias: 'Total', ref: 'A' }))
      .toBe('Total = a * b · only A')
    expect(transformationSummary({ kind: 'filterRows', expression: '' })).toBe('Not set up yet')
    expect(transformationSummary({ kind: 'organize' })).toBe('Not set up yet')
    expect(transformationSummary({ kind: 'organize', exclude: ['a'], order: ['b'] })).toBe('1 field hidden, reordered')
    expect(transformationSummary({ kind: 'sortBy', field: 'x', desc: true })).toBe('x, descending')
    expect(transformationSummary({ kind: 'reduce', calcs: ['lastNotNull', 'mean'] })).toBe('Last (not empty), Mean')
    expect(transformationSummary({ kind: 'pivot', row: 'a', column: '', value: 'c' })).toBe('Not set up yet')
    expect(calcLabel('max')).toBe('Max')
  })
})

describe('organize rows and debug cells', () => {
  it('orders listed fields first and keeps names only the settings know', () => {
    expect(organizeRows({ kind: 'organize', order: ['b', 'b'], exclude: ['gone'] }, ['a', 'b', 'c'])).toEqual(['b', 'a', 'c', 'gone'])
  })
  it('formats cells compactly', () => {
    expect(debugCell({ name: 'v', type: 'number', values: [] }, 1.234567, 'en')).toBe('1.2346')
    expect(debugCell({ name: 'v', type: 'number', values: [] }, null, 'en')).toBe('–')
    // Midday UTC: 2 January in every zone the suite runs in (CI also runs it as America/Chicago).
    expect(debugCell({ name: 't', type: 'time', values: [] }, Date.UTC(2026, 0, 2, 12, 4, 5), 'en')).toMatch(/1\/2\/26/)
    expect(debugCell({ name: 's', type: 'string', values: [] }, 'x', 'en')).toBe('x')
  })
})

describe('preview data for the editors', () => {
  const frame = (ref: string): QueryResult => ({ widget: 'w', ref, status: 'ok', frame: { fields: [] } })
  it('runs the steps over the visible, expression-evaluated frames', () => {
    const widget = { type: 'table' as const, queries: [{ ref: 'A', source: 'alarms' as const }, { ref: 'B', source: 'alarms' as const, hidden: true }], transformations: [limit(1)] }
    const data = previewData(widget, [frame('A'), frame('B')])
    expect(data.raw?.map((r) => r.ref)).toEqual(['A', 'B'])
    expect(data.input?.map((r) => r.ref)).toEqual(['A'])
    expect(data.steps).toHaveLength(1)
    expect(vi.mocked(transformSteps)).toHaveBeenCalledWith([limit(1)], data.input)
    expect(previewData(widget, undefined)).toEqual({ raw: undefined, input: undefined, steps: [] })
  })
  it('survives an engine failure', () => {
    vi.mocked(transformSteps).mockImplementationOnce(() => {
      throw new Error('boom')
    })
    expect(previewData({ type: 'table', transformations: [limit(1)] }, [frame('A')]).steps).toEqual([])
  })
})
