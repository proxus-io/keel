import { describe, expect, it } from 'vitest'
import type { KpiWidgetMeta, ListWidgetMeta } from '../src/api/dashboardTypes'
import {
  aggregateValue, changeOf, chartPoints, dashboardEntities, dashboardOfChoice, kpiRequests, listRequest, startPageChoice, widgetAggregate,
} from '../src/views/dashboard/dashboardModel'
import { parseInline, parseMarkdown, safeHref } from '../src/views/dashboard/markdown'
import { product } from './fixtures'

const kpi = (extra: Partial<KpiWidgetMeta> = {}): KpiWidgetMeta =>
  ({ id: 'K', kind: 'kpi', caption: 'K', span: 3, entity: product.id, aggregate: 'count', ...extra })

describe('dashboard KPIs', () => {
  const now = Date.parse('2026-12-06T12:00:00Z')

  it('asks for the totals with the widget filter, and the previous period when comparing', () => {
    const filter = { field: 'Status', op: 'eq' as const, value: 'Active' }
    expect(kpiRequests(product, kpi({ filter }), now)).toEqual({ current: { filter, aggregates: [{ field: 'Id', fn: 'count' }] }, previous: null })
    const { current, previous } = kpiRequests(product, kpi({ aggregate: 'sum', member: 'Price', filter, compare: { member: 'ReleasedOn', days: 30 } }), now)
    expect(current).toEqual({
      filter: { and: [filter, { field: 'ReleasedOn', op: 'ge', value: '2026-11-06' }] },
      aggregates: [{ field: 'Price', fn: 'sum' }],
    })
    expect(previous?.filter).toEqual({ and: [filter, { field: 'ReleasedOn', op: 'ge', value: '2026-10-07' }, { field: 'ReleasedOn', op: 'lt', value: '2026-11-06' }] })
  })

  it('uses ISO date-times for date-time members', () => {
    const { current } = kpiRequests(product, kpi({ compare: { member: 'UpdatedAt', days: 1 } }), now)
    expect(current.filter).toEqual({ field: 'UpdatedAt', op: 'ge', value: '2026-12-05T12:00:00.000Z' })
  })

  it('reads counts and aggregates, and the relative change', () => {
    const group = { count: 7, aggregates: { 'Sum(Price)': 120 } }
    expect(aggregateValue(group, null)).toBe(7)
    expect(aggregateValue(group, widgetAggregate(kpi({ aggregate: 'sum', member: 'Price' })))).toBe(120)
    expect(aggregateValue(undefined, null)).toBeNull()
    expect(changeOf(120, 100)).toBeCloseTo(0.2)
    expect(changeOf(80, 100)).toBeCloseTo(-0.2)
    expect(changeOf(5, 0)).toBeNull()
    expect(changeOf(null, 3)).toBeNull()
  })
})

describe('dashboard charts and lists', () => {
  it('keeps the largest groups and sums the rest into Others (sums and counts only)', () => {
    const groups = [{ key: 'a', count: 1, aggregates: {} }, { key: 'b', count: 5, aggregates: {} }, { key: null, count: 3, aggregates: {} },
      { key: 'c', count: 2, aggregates: {} }]
    const points = chartPoints(groups, null, 2, (k) => (k === null || k === undefined ? '(empty)' : String(k)), 'Others')
    expect(points).toEqual([
      { key: 'b', label: 'b', value: 5 },
      { key: '', label: '(empty)', value: 3 },
      { key: '$others', label: 'Others', value: 3 },
    ])
    const avg = chartPoints(groups.map((g) => ({ ...g, aggregates: { 'Avg(Price)': g.count } })), { field: 'Price', fn: 'avg' }, 2, String, 'Others')
    expect(avg.map((p) => p.key)).toEqual(['b', ''])
  })

  it('selects the key with the view columns and sorts by the widget, else the view', () => {
    const widget: ListWidgetMeta = { id: 'L', kind: 'list', caption: 'L', span: 6, entity: product.id, take: 5, sort: { field: 'UpdatedAt', desc: true } }
    expect(listRequest(product, widget, ['Name', 'Price'])).toEqual({
      filter: null, sort: [{ field: 'UpdatedAt', desc: true }], select: ['Id', 'Name', 'Price'], take: 5,
    })
    expect(listRequest(product, { ...widget, sort: undefined }, ['Id'], [{ field: 'Name' }]).sort).toEqual([{ field: 'Name' }])
  })

  it('lists the entities to refresh and maps start-page choices back to dashboards', () => {
    const dashboard = {
      id: 'Demo.Ops', caption: 'Ops', order: 0, refreshSeconds: 0,
      widgets: [kpi(), kpi({ id: 'K2' }), { id: 'T', kind: 'text' as const, caption: 'T', span: 6, markdown: 'x' }],
    }
    expect(dashboardEntities(dashboard)).toEqual([product.id])
    expect(startPageChoice('Demo.Ops')).toBe('Demo-Ops')
    expect(dashboardOfChoice([dashboard], 'Demo-Ops')).toBe('Demo.Ops')
    expect(dashboardOfChoice([dashboard], 'home')).toBeNull()
  })
})

describe('safe markdown', () => {
  it('parses headings, lists, emphasis, code and rules', () => {
    expect(parseMarkdown('## Title\n\nSome **bold** and *em* text\nwrapped.\n\n- one\n- `two`\n\n1. first\n2. second\n\n---')).toEqual([
      { type: 'heading', level: 2, children: [{ type: 'text', text: 'Title' }] },
      { type: 'paragraph', children: [
        { type: 'text', text: 'Some ' }, { type: 'strong', children: [{ type: 'text', text: 'bold' }] }, { type: 'text', text: ' and ' },
        { type: 'em', children: [{ type: 'text', text: 'em' }] }, { type: 'text', text: ' text wrapped.' },
      ] },
      { type: 'list', ordered: false, items: [[{ type: 'text', text: 'one' }], [{ type: 'code', text: 'two' }]] },
      { type: 'list', ordered: true, items: [[{ type: 'text', text: 'first' }], [{ type: 'text', text: 'second' }]] },
      { type: 'rule' },
    ])
  })

  it('never interprets HTML and drops unsafe links', () => {
    expect(parseInline('<img src=x onerror=alert(1)>')).toEqual([{ type: 'text', text: '<img src=x onerror=alert(1)>' }])
    expect(parseInline('[x](javascript:alert(1))')).toEqual([{ type: 'text', text: 'x' }, { type: 'text', text: ')' }])
    expect(parseInline('[docs](https://example.org/a)')).toEqual([{ type: 'link', href: 'https://example.org/a', children: [{ type: 'text', text: 'docs' }] }])
    expect(safeHref('/Demo.Order')).toBe('/Demo.Order')
    expect(safeHref('//evil.example')).toBeNull()
    expect(safeHref('data:text/html,x')).toBeNull()
    expect(safeHref('mailto:a@b.c')).toBe('mailto:a@b.c')
  })
})
