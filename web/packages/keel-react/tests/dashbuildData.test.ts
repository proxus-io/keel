import { describe, expect, it } from 'vitest'
import { suggestWidgets, widgetCatalog, compatibleKinds } from '../src/dashboards/builder/model/catalog'
import { createWidget, defaultQuery, ensureObjectVariable, groupPath } from '../src/dashboards/builder/model/queryFactory'
import { buildTemplate } from '../src/dashboards/builder/model/templates'
import { switchType } from '../src/dashboards/builder/model/switchType'
import { emptyDoc } from '../src/dashboards/builder/model/docOps'
import { validateDoc } from '../src/dashboards/builder/model/validate'
import { defaultVariables, previewRequest, widgetResults } from '../src/dashboards/builder/model/preview'
import { filterDashboards, folderTree, navigationOrder, sortDashboards } from '../src/dashboards/builder/model/listModel'
import { ALL_VARIABLE_VALUE, type DashboardSummary } from '../src/dashboards/model/wire'
import type { WidgetDefinition } from '../src/dashboards/registry'
import { fakeMeta, machine, order, telemetry } from './dashbuildFixtures'

const catalog = widgetCatalog([])

describe('widget picker suggestions', () => {
  it('ranks widget kinds by data source', () => {
    expect(suggestWidgets(catalog, 'telemetry')[0]!.type).toBe('timeseries')
    expect(suggestWidgets(catalog, 'entity').slice(0, 3).map((e) => e.type)).toEqual(['stat', 'bar', 'pie'])
    expect(suggestWidgets(catalog, 'alarms').map((e) => e.type)).toEqual(['alarms'])
    expect(suggestWidgets(catalog, 'static').map((e) => e.type)).toEqual(['markdown', 'clock', 'image', 'links'])
    expect(suggestWidgets(catalog, 'objectSeries').map((e) => e.type)).toContain('state')
  })
  it('prefers registered definitions and appends custom kinds', () => {
    const custom = { type: 'sankey', label: 'x', sources: ['entity'], defaultSize: { w: 4, h: 4 }, create: () => ({ type: 'bar' }), Component: () => null } as unknown as WidgetDefinition
    const stat = { type: 'stat', label: 'mine', sources: ['entity'], defaultSize: { w: 3, h: 3 }, create: () => ({ type: 'stat' }), Component: () => null } as unknown as WidgetDefinition
    const merged = widgetCatalog([stat, custom])
    expect(merged.find((e) => e.type === 'stat')!.definition).toBe(stat)
    expect(merged.find((e) => e.type === 'stat')!.defaultSize).toEqual({ w: 3, h: 3 })
    expect(suggestWidgets(merged, 'entity').map((e) => e.type)).toContain('sankey')
    expect(suggestWidgets(merged, 'telemetry').map((e) => e.type)).not.toContain('stat')
  })
  it('lists kinds compatible with the queries of a widget', () => {
    const kinds = compatibleKinds(catalog, { type: 'pie', queries: [{ ref: 'A', source: 'entity', entity: 'X' }] }).map((e) => e.type)
    expect(kinds).toContain('bar')
    expect(kinds).not.toContain('timeseries')
  })
})

describe('default queries from meta', () => {
  it('builds queries per source and kind', () => {
    expect(defaultQuery('telemetry', 'timeseries', telemetry)).toMatchObject({ source: 'telemetry', entity: 'Demo.Reading', series: [{ field: 'Temperature', fn: 'avg' }] })
    expect(defaultQuery('telemetry', 'bar', telemetry)).toMatchObject({ splitBy: 'Line' })
    expect(defaultQuery('entity', 'bar', order)).toMatchObject({ groupBy: 'Status', aggregates: [{ fn: 'count' }], timeField: 'PlacedAt' })
    expect(defaultQuery('entity', 'stat', order)).toMatchObject({ compare: true })
    const plain = { ...order, members: order.members.filter((m) => m.name !== 'PlacedAt') }
    expect(defaultQuery('entity', 'stat', plain)).not.toHaveProperty('compare') // compare needs a time field
    const named = { ...order, members: order.members.map((m) => (m.name === 'Customer' ? { ...m, lookupPath: 'Customer.Name' } : m)) }
    expect(groupPath(named.members.find((m) => m.name === 'Customer')!)).toBe('Customer.Name')
    expect(groupPath(order.members.find((m) => m.name === 'Customer')!)).toBe('Customer')
    expect(defaultQuery('objectSeries', 'gauge', machine, { objectParam: 'machine' })).toMatchObject({ source: 'latest', ids: { param: 'machine' }, series: ['Speed'] })
    expect(defaultQuery('objectSeries', 'timeseries', machine)).toMatchObject({ source: 'objectSeries', id: { param: 'this' } })
    expect(defaultQuery('static', 'markdown', undefined)).toBeUndefined()
  })
  it('names widgets after their data and adds an object variable when needed', () => {
    const entry = catalog.find((e) => e.type === 'timeseries')!
    expect(createWidget(entry, 'telemetry', telemetry).title).toBe('Reading · Temperature')
    expect(createWidget({ ...entry, create: () => ({ type: 'timeseries', title: '' }) }, 'telemetry', telemetry).title).toBe('Reading · Temperature')
    const bar = catalog.find((e) => e.type === 'bar')!
    expect(createWidget(bar, 'entity', order).title).toBe('Order by Status')
    expect(createWidget(catalog.find((e) => e.type === 'stat')!, 'entity', order).title).toBe('Order count')
    expect(createWidget(catalog.find((e) => e.type === 'alarms')!, 'alarms', undefined).title).toBe('Alarms')
    const ensured = ensureObjectVariable(emptyDoc('x'), machine)
    expect(ensured.name).toBe('machine')
    expect(ensureObjectVariable(ensured.doc, machine).doc).toBe(ensured.doc)
    expect(ensureObjectVariable({ ...emptyDoc('x'), context: { entity: machine.id } }, machine).name).toBe('this')
  })
  it('switches the kind keeping what fits', () => {
    const bar = createWidget(catalog.find((e) => e.type === 'bar')!, 'entity', order)
    const pie = switchType({ ...bar, title: 'Orders', links: [{ title: 'x', target: '/x' }] }, catalog.find((e) => e.type === 'pie')!, fakeMeta([order]))
    expect(pie).toMatchObject({ type: 'pie', title: 'Orders', queries: bar.queries })
    const ts = switchType(bar, catalog.find((e) => e.type === 'timeseries')!, fakeMeta([order]))
    expect(ts.type).toBe('timeseries')
    const md = switchType(bar, catalog.find((e) => e.type === 'markdown')!, fakeMeta([order]))
    expect(md.queries).toBeUndefined()
  })
})

describe('starter templates', () => {
  const meta = fakeMeta([telemetry, machine, order], true)
  it('builds valid documents from meta', () => {
    for (const id of ['plant', 'machine', 'kpis'] as const) {
      const doc = buildTemplate(id, meta, id, catalog)
      expect(doc, id).not.toBeNull()
      expect(validateDoc(JSON.parse(JSON.stringify(doc))).ok, id).toBe(true)
    }
    const plant = buildTemplate('plant', meta, 'P', catalog)!
    expect(Object.values(plant.elements).map((w) => w.type)).toEqual(['stat', 'timeseries', 'alarms'])
    const machineDoc = buildTemplate('machine', meta, 'M', catalog)!
    expect(machineDoc.context).toEqual({ entity: 'Demo.Machine' })
    expect(Object.values(machineDoc.elements).map((w) => w.type)).toEqual(['gauge', 'statetimeline', 'table'])
    const kpis = buildTemplate('kpis', meta, 'K', catalog)!
    expect(Object.values(kpis.elements).map((w) => w.type)).toEqual(['stat', 'bar', 'pie'])
    for (const doc of [plant, machineDoc, kpis]) for (const w of Object.values(doc.elements)) expect(w.title, w.type).toBeTruthy()
  })
  it('skips widgets without data and templates without any', () => {
    expect(buildTemplate('machine', fakeMeta([telemetry]), 'M', catalog)).toBeNull()
    expect(buildTemplate('kpis', fakeMeta([telemetry]), 'K', catalog)).toBeNull()
    const noAlarms = buildTemplate('plant', fakeMeta([telemetry]), 'P', catalog)!
    expect(Object.values(noAlarms.elements).map((w) => w.type)).toEqual(['stat', 'timeseries'])
    const seriesOnly = buildTemplate('plant', fakeMeta([machine]), 'P', catalog)!
    expect(seriesOnly.variables?.[0]).toMatchObject({ kind: 'object', entity: 'Demo.Machine' })
    expect(buildTemplate('plant', fakeMeta([]), 'P', catalog)).toBeNull()
  })
})

describe('preview request', () => {
  it('sends the server queries (hidden ones too, no expressions) with variable defaults', () => {
    const doc = {
      ...emptyDoc('x'),
      variables: [
        { kind: 'object' as const, name: 'm', entity: 'Demo.Machine', default: 'first' as const },
        { kind: 'object' as const, name: 'all', entity: 'Demo.Machine', default: 'all' as const },
        { kind: 'choice' as const, name: 'c', options: [{ value: 'a' }], default: ['a'] },
      ],
    }
    const widget = {
      type: 'stat' as const,
      queries: [
        { ref: 'A', source: 'alarms' as const },
        { ref: 'B', source: 'alarms' as const, hidden: true },
        { ref: 'C', source: 'expression' as const, expression: '$A + $B' },
      ],
    }
    const request = previewRequest(doc, 'w1', widget, 333, null, { m: 'id-1' })!
    expect(request.queries.map((q) => q.query.ref)).toEqual(['A', 'B'])
    expect(request.queries[0]!.width).toBe(350)
    expect(request.variables).toEqual({ m: ['id-1'], all: [ALL_VARIABLE_VALUE], c: ['a'] })
    expect(defaultVariables(doc)).toEqual({ all: [ALL_VARIABLE_VALUE], c: ['a'] })
    expect(previewRequest(doc, 'w', { type: 'markdown' }, 300)).toBeNull()
    expect(previewRequest(doc, 'w', { type: 'stat', queries: [{ ref: 'A', source: 'expression', expression: '1' }] }, 300)).toBeNull()
    const results = widgetResults({
      time: { from: '', to: '', zone: '' },
      results: [{ widget: 'w1', ref: 'B', status: 'forbidden' }, { widget: 'w1', ref: 'A', status: 'forbidden' }, { widget: 'w2', ref: 'A', status: 'forbidden' }],
    }, 'w1', widget)
    expect(results?.map((r) => r.ref)).toEqual(['A', 'B'])
  })
})

describe('list page model', () => {
  const s = (id: string, extra: Partial<DashboardSummary>): DashboardSummary => ({
    id, kind: 'runtime', title: id, folder: '', tags: [], sharing: { scope: 'personal' }, canEdit: true, mine: true, ...extra,
  })
  const items = [
    s('Alpha', { folder: 'Plants/Istanbul', tags: ['energy'], updatedAt: '2026-01-02' }),
    s('Beta', { folder: 'Plants/Izmir', sharing: { scope: 'tenant' }, updatedAt: '2026-01-03' }),
    s('Gamma', { folder: 'Sales', ownerName: 'Ayşe' }),
    s('Code.Board', { kind: 'code', canEdit: false, mine: false }),
  ]
  it('builds the folder tree', () => {
    const tree = folderTree(items)
    expect(tree.map((n) => [n.name, n.count])).toEqual([['Plants', 2], ['Sales', 1]])
    expect(tree[0]!.children.map((n) => n.path)).toEqual(['Plants/Istanbul', 'Plants/Izmir'])
  })
  it('filters by search, folder, tags and tab', () => {
    const f = (o: Partial<Parameters<typeof filterDashboards>[1]>) => filterDashboards(items, { search: '', folder: '', tags: [], tab: 'all', ...o }).map((i) => i.id)
    expect(f({ folder: 'Plants' })).toEqual(['Alpha', 'Beta'])
    expect(f({ tags: ['energy'] })).toEqual(['Alpha'])
    expect(f({ search: 'ayşe' })).toEqual(['Gamma'])
    expect(f({ tab: 'shared' })).toEqual(['Beta', 'Code.Board'])
    expect(f({ tab: 'personal' })).toEqual(['Alpha', 'Gamma'])
  })
  it('orders starred first and builds the navigation', () => {
    expect(sortDashboards(items, ['Gamma']).map((i) => i.id).slice(0, 3)).toEqual(['Gamma', 'Beta', 'Alpha'])
    expect(navigationOrder(items, ['Beta'], ['Gamma'], 2).map((i) => i.id)).toEqual(['Beta', 'Gamma'])
    expect(navigationOrder(items, [], [], 10).map((i) => i.id)).not.toContain('Code.Board')
  })
})
