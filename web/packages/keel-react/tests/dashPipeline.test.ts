import { describe, expect, it } from 'vitest'
import { processResults } from '../src/dashboards/data/pipeline'
import { widgetItems } from '../src/dashboards/data/requests'
import type { DashboardWidget, WidgetQuery } from '../src/dashboards/model/doc'
import type { QueryResult } from '../src/dashboards/model/wire'

const widget = (queries: WidgetQuery[], extra: Partial<DashboardWidget> = {}): DashboardWidget => ({ type: 'table', queries, ...extra } as DashboardWidget)
const entityQ = (ref: string, hidden?: boolean): WidgetQuery => ({ ref, source: 'entity', entity: 'Demo.Order', ...(hidden ? { hidden } : {}) } as WidgetQuery)
const exprQ = (ref: string, expression: string): WidgetQuery => ({ ref, source: 'expression', expression } as WidgetQuery)
const groups = (ref: string, counts: number[]): QueryResult => ({
  widget: 'w', ref, status: 'ok',
  frame: { fields: [{ name: 'Region', type: 'string', values: ['North', 'South', 'East'].slice(0, counts.length) }, { name: 'count', type: 'number', values: counts }] },
})

describe('widget result pipeline', () => {
  it('keeps undefined (loading) as undefined', () => {
    expect(processResults(widget([entityQ('A')]), undefined)).toEqual({ results: undefined, issues: [] })
  })

  it('evaluates expressions over hidden results, drops hidden results, then transforms', () => {
    const w = widget([entityQ('A', true), entityQ('B', true), exprQ('C', '$A.count / $B.count * 100')], {
      transformations: [{ kind: 'sortBy', field: 'C', desc: true }, { kind: 'organize', rename: { C: { en: 'Share' } } }],
    })
    const out = processResults(w, [groups('A', [1, 3, 5]), groups('B', [4, 4, 10])])
    expect(out.issues).toEqual([])
    expect(out.results!.map((r) => r.ref)).toEqual(['C'])
    const r = out.results![0]!
    if (r.status !== 'ok') throw new Error(r.status)
    expect(r.frame.fields.map((f) => [f.name, f.caption ?? null, f.values])).toEqual([['Region', null, ['South', 'East', 'North']], ['C', 'Share', [75, 50, 25]]])
  })

  it('reports transformation issues next to the results', () => {
    const w = widget([entityQ('A')], { transformations: [{ kind: 'filterRows', expression: 'count >' }] })
    const out = processResults(w, [groups('A', [1])])
    expect(out.issues).toHaveLength(1)
    expect(out.issues[0]!.index).toBe(0)
    expect(out.results).toHaveLength(1)
  })

  it('never sends expression queries to the server', () => {
    const items = widgetItems('w', widget([entityQ('A', true), exprQ('C', '$A * 2')]), 400, null)
    expect(items.map((i) => i.query.ref)).toEqual(['A'])
  })
})
