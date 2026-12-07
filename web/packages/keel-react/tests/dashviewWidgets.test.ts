import { MantineProvider } from '@mantine/core'
import { createElement, type ComponentType } from 'react'
import { renderToString } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { t } from '../src/i18n/i18n'
import { getWidget, listWidgets, type WidgetRenderProps } from '../src/dashboards/registry'
import { registerBuiltinWidgets } from '../src/dashboards/widgets'
import { gaugeOption, gaugeStops } from '../src/dashboards/widgets/GaugeWidget'
import { barOption } from '../src/dashboards/widgets/BarWidget'
import { pieOption } from '../src/dashboards/widgets/PieWidget'
import { categoryData, sortCategories, topCategories } from '../src/dashboards/widgets/categories'
import { stateSegments } from '../src/dashboards/widgets/StateTimelineWidget'
import { changeRatio, tileGrid } from '../src/dashboards/widgets/StatWidget'
import { alarmFilterOf } from '../src/dashboards/widgets/ObjectWidgets'
import { safeImageUrl } from '../src/dashboards/widgets/ContentWidgets'
import { clockZone } from '../src/dashboards/widgets/ClockWidget'
import { interpolate, linkSearch, linkTarget } from '../src/dashboards/widgets/links'
import { sparkPoints } from '../src/dashboards/charts/MiniSpark'
import { axisRange, layoutAxes } from '../src/dashboards/charts/axes'
import { contrastRatio, readableFill } from '../src/dashboards/format/contrast'
import { gaugeGeometry } from '../src/dashboards/widgets/GaugeWidget'
import { pieLabelsCrowded } from '../src/dashboards/widgets/PieWidget'
import { buildChartTheme } from '../src/dashboards/charts/chartTheme'
import { DEFAULT_THEME } from '@mantine/core'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import type { DashboardWidget } from '../src/dashboards/model/doc'
import type { DataFrame, QueryResult } from '../src/dashboards/model/wire'
import type { OkResult } from '../src/dashboards/data/frames'

registerBuiltinWidgets()

const theme = buildChartTheme(DEFAULT_THEME, 'light|')
const ok = (frame: DataFrame, ref = 'A'): OkResult => ({ widget: 'w', ref, status: 'ok', frame })
const ts: DataFrame = { fields: [
  { name: 'time', type: 'time', values: [1000, 2000, 3000] },
  { name: 'Avg(Temp)', type: 'number', caption: 'Temperature', unit: 'Cel', values: [20, 21.5, 23] },
] }
const groups: DataFrame = { fields: [
  { name: 'Line', type: 'string', entity: 'Demo.Order', member: 'Line', values: ['L1', 'L2', 'L3', null] },
  { name: 'count', type: 'number', values: [5, 9, 2, 1] },
] }
const rows: DataFrame = { fields: [
  { name: 'Id', type: 'id', entity: 'Demo.Machine', values: ['m1', 'm2'] },
  { name: 'Name', type: 'string', values: ['Press 1', 'Press 2'] },
  { name: 'State', type: 'number', values: [1, 3] },
] }

const render = (type: string, results: QueryResult[] | undefined, widget: Partial<DashboardWidget> = {}): string => {
  const def = getWidget(type)!
  const props: WidgetRenderProps = {
    id: 'w1',
    widget: { type: type as DashboardWidget['type'], title: 'Widget', queries: [{ ref: 'A', source: 'entity', entity: 'Demo.Order' }], ...widget },
    results,
    time: { from: '2026-12-07T00:00:00Z', to: '2026-12-07T06:00:00Z', zone: 'UTC' },
    width: 480,
    height: 240,
  }
  return renderToString(createElement(MantineProvider, null, createElement(def.Component as ComponentType<WidgetRenderProps>, props)))
}

describe('widget registry', () => {
  it('registers every v1 widget kind with a size, sources and a template', () => {
    expect(listWidgets().map((w) => w.type)).toEqual(expect.arrayContaining(
      ['timeseries', 'stat', 'gauge', 'bargauge', 'state', 'statetimeline', 'bar', 'pie', 'table', 'list', 'alarms', 'markdown', 'image', 'links', 'clock']))
    for (const w of listWidgets()) {
      expect(w.create().type).toBe(w.type)
      expect(w.defaultSize.w).toBeGreaterThan(0)
      expect(t(w.label)).not.toBe(w.label)
    }
    expect(['markdown', 'stat', 'gauge', 'timeseries'].every((k) => getWidget(k)?.OptionsEditor)).toBe(true)
  })
})

describe('widget states and renders', () => {
  it('shows skeleton, forbidden, error and empty states', () => {
    expect(render('stat', undefined)).toContain('keel-dash-loading')
    expect(render('stat', [{ widget: 'w1', ref: 'A', status: 'forbidden' }])).toContain("You don&#x27;t have access to this data")
    expect(render('bar', [{ widget: 'w1', ref: 'A', status: 'error', code: 'timeout', message: 'Took too long' }])).toContain('Took too long')
    expect(render('table', [ok({ fields: [{ name: 'x', type: 'number', values: [] }] })])).toContain('keel-dash-empty')
  })

  it('renders data widgets with fake frames (charts mount their canvas lazily)', () => {
    const stat = render('stat', [ok({ ...ts, previous: { 'Avg(Temp)': 20 } })], { fieldConfig: { defaults: { decimals: 1 } } })
    expect(stat).toContain('23.0')
    expect(stat).toContain('°C')
    expect(stat).toContain('keel-dash-delta')
    expect(render('timeseries', [ok(ts)])).toContain('keel-dash-uplot')
    for (const type of ['gauge', 'bar', 'pie', 'statetimeline']) expect(render(type, [ok(type === 'statetimeline' ? ts : groups)])).toContain('keel-dash-echart')
    const gauge = render('bargauge', [ok(groups)], { fieldConfig: { defaults: { max: 10, thresholds: [{ value: null, color: 'green' }, { value: 8, color: 'red' }] } } })
    expect(gauge.match(/data-testid="keel-dash-bargauge-row"/g)).toHaveLength(4)
    const lamps = render('state', [ok(rows)], { fieldConfig: { defaults: { mappings: [{ type: 'value', value: '1', text: 'Running', color: 'green' }, { type: 'value', value: '3', text: 'Down', color: 'red' }] } } })
    expect(lamps).toContain('Running')
    expect(lamps).toContain('Down')
    expect(lamps).toContain('Press 2')
    const table = render('table', [ok(rows)])
    expect(table).toContain('Press 1')
    expect(table.match(/keel-dash-table-row/g)).toHaveLength(2)
    expect(render('table', [ok(ts)])).toContain('Temperature')
  })

  it('renders content widgets', () => {
    expect(render('markdown', undefined, { queries: [], options: { content: '# Shift report\nAll **good**' } })).toContain('<strong>good</strong>')
    expect(render('image', undefined, { queries: [], options: { url: 'javascript:alert(1)' } })).toContain('keel-dash-empty')
    expect(render('image', undefined, { queries: [], options: { url: 'https://example.com/a.png', fit: 'cover' } })).toContain('object-fit:cover')
    expect(render('links', undefined, { queries: [], links: [{ title: 'Orders', target: '/Demo.Order' }] })).toContain('Orders')
  })
})

describe('widget models', () => {
  it('shapes categories: sort, top-N with Others', () => {
    const data = categoryData([ok(groups)], '(empty)')
    expect(data.categories).toEqual(['L1', 'L2', 'L3', '(empty)'])
    const sorted = sortCategories(data, 'desc')
    expect(sorted.categories).toEqual(['L2', 'L1', 'L3', '(empty)'])
    const top = topCategories(data, 2, 'Others')
    expect(top.categories).toEqual(['L1', 'L2', 'Others'])
    expect(top.series[0]!.values).toEqual([5, 9, 3])
    expect(top.keys).toEqual(['L1', 'L2', null])
    const without = topCategories(data, 2, null)
    expect(without.categories).toEqual(['L1', 'L2'])
    expect(without.series[0]!.values).toEqual([5, 9])
  })

  it('builds themed ECharts options', () => {
    const data = categoryData([ok(groups)], '(empty)')
    const bar = barOption(data, [{ label: 'Count', color: 'red', format: String }], { orientation: 'horizontal', top: 0, others: true, stacked: false, showValues: true, sort: 'none' }, theme) as { yAxis: { type: string }; series: unknown[] }
    expect(bar.yAxis.type).toBe('category')
    expect(bar.series).toHaveLength(1)
    const pie = pieOption([{ name: 'A', value: 3, color: 'red' }, { name: 'B', value: 1, color: 'blue' }], { donut: true, legend: 'right', labels: 'percent', top: 8 }, theme, String, { width: 400, height: 200 }) as { graphic: { style: { text: string } }[] }
    expect(pie.graphic[0]!.style.text).toBe('4')
    const steps = [{ value: null, color: 'green' }, { value: 50, color: 'orange' }, { value: 90, color: 'red' }]
    expect(gaugeStops({ thresholds: steps }, 0, 100, (c) => c, 'grey').map(([f]) => f)).toEqual([0.5, 0.9, 1])
    const g = gaugeOption([{ label: '', value: 72, config: { min: 0, max: 100, thresholds: steps }, text: '72' }], { reduce: 'last', showThresholdArcs: true, showTicks: false }, theme, { width: 300, height: 200 }) as { series: { max: number }[] }
    expect(g.series[0]!.max).toBe(100)
  })

  it('merges state bands and computes stat helpers', () => {
    const frame: DataFrame = { fields: [{ name: 'time', type: 'time', values: [0, 10, 20, 30] }, { name: 'State', type: 'number', values: [1, 1, 3, 1] }] }
    const widget: DashboardWidget = { type: 'statetimeline', fieldConfig: { defaults: { mappings: [{ type: 'value', value: '1', text: 'Run', color: 'green' }, { type: 'value', value: '3', text: 'Down', color: 'red' }] } } }
    const { rows: names, segments } = stateSegments(widget, [ok(frame)], 40)
    expect(names).toEqual(['State'])
    expect(segments.map((s) => [s.start, s.end, s.text, s.color])).toEqual([[0, 20, 'Run', 'green'], [20, 30, 'Down', 'red'], [30, 40, 'Run', 'green']])
    expect(changeRatio(110, 100)).toBeCloseTo(0.1)
    expect(changeRatio(5, 0)).toBeNull()
    expect(tileGrid(4, 800, 200)).toEqual({ cols: 4, rows: 1 })
    expect(tileGrid(4, 300, 300)).toEqual({ cols: 2, rows: 2 })
    expect(sparkPoints([1, null, 3], 100, 20).map((p) => p && Math.round(p.y))).toEqual([18, null, 2])
  })

  it('maps alarm queries, image URLs, clock zones and drill-down links', () => {
    expect(alarmFilterOf({ ref: 'A', source: 'alarms', state: 'unacknowledged', minSeverity: 'warning', entity: 'Demo.Machine', ids: { param: 'm' } }, { m: ['m1'] }))
      .toMatchObject({ states: ['active', 'cleared'], severities: ['warning', 'critical'], scopeEntity: 'Demo.Machine', scope: 'm1' })
    expect(safeImageUrl('/logo.png')).toBe('/logo.png')
    expect(safeImageUrl('//evil.com/x.png')).toBeNull()
    expect(safeImageUrl('data:image/png;base64,AAA')).toBeNull()
    expect(clockZone('utc', undefined)).toBe('UTC')
    expect(clockZone('Europe/Istanbul', undefined)).toBe('Europe/Istanbul')
    expect(interpolate('/Demo.Machine/${__id}?l=${line}', { __id: 'a b', line: ['L1', 'L2'] }, true)).toBe('/Demo.Machine/a%20b?l=L1%2CL2')
    expect(linkTarget('javascript:alert(1)')).toBeNull()
    expect(linkTarget('https://example.com')).toEqual({ kind: 'external', href: 'https://example.com' })
    expect(linkTarget('Demo.Plant')).toEqual({ kind: 'route', to: '/_keel/dashboards/Demo.Plant' })
    expect(linkTarget('abc123', 'from=now-1h')).toEqual({ kind: 'route', to: '/_keel/d/abc123?from=now-1h' })
    expect(linkSearch({ keepTime: true, keepVariables: true }, { from: 'now-1h' }, { m: ['1', '2'] })).toBe('from=now-1h&var-m=1&var-m=2')
  })

  it('puts each unit on its own y axis unless shared or overridden', () => {
    const c = 'red'
    const auto = layoutAxes([{ unit: 'Cel', color: c }, { unit: 'mm/s', color: 'blue' }, { unit: 'Cel', color: c }], 'auto')
    expect(auto.axes.map((a) => [a.scale, a.side, a.unit, a.color])).toEqual([['y', 'left', 'Cel', null], ['y2', 'right', 'mm/s', 'blue']])
    expect(auto.scaleOf).toEqual(['y', 'y2', 'y'])
    expect(layoutAxes([{ unit: 'Cel', color: c }, { unit: 'mm/s', color: c }], 'single').axes).toHaveLength(1)
    const hidden = layoutAxes([{ unit: 'Cel', color: c }, { unit: 'kW', placement: 'hidden', color: c }, { unit: '%', placement: 'left', color: c }], 'auto')
    expect(hidden.axes.map((a) => [a.side, a.show])).toEqual([['left', true], ['right', false], ['left', true]])
    expect(axisRange({}, 10, 20)).toEqual([9.4, 20.6])
    expect(axisRange({}, 0.02, 1)[0]).toBe(0)
    expect(axisRange({ softMin: 0, softMax: 100 }, 40, 60)).toEqual([0, 100])
    expect(axisRange({ softMax: 100 }, 40, 130)[1]).toBeGreaterThan(130)
    expect(axisRange({ min: 5, max: 6 }, 0, 100)).toEqual([5, 6])
  })

  it('keeps filled tiles at AA contrast and sizes gauges and pies', () => {
    for (const fill of ['rgb(224, 49, 49)', 'rgb(250, 176, 5)', 'rgb(47, 158, 68)', '#1971c2', 'rgb(255, 255, 255)']) {
      const r = readableFill(fill)
      const text = r.text === 'white' ? 'rgb(255, 255, 255)' : r.text
      expect(contrastRatio(r.background, text), fill).toBeGreaterThanOrEqual(4.5)
    }
    for (const [w, h] of [[120, 110], [300, 260], [640, 560]] as const) {
      const g = gaugeGeometry(w, h, 11, false)
      expect(g.cy + 0.5 * g.r + g.bottom).toBeLessThanOrEqual(h)
      expect(2 * g.r).toBeLessThanOrEqual(w)
      expect(g.width / g.r).toBeLessThanOrEqual(0.2)
    }
    const s = (v: number) => ({ name: String(v), value: v, color: 'red' })
    expect(pieLabelsCrowded([s(50), s(30), s(20)], 100)).toBe(false)
    expect(pieLabelsCrowded([s(50), s(30), s(20), s(1), s(1)], 100)).toBe(true)
    expect(pieLabelsCrowded([s(50), s(50)], 40)).toBe(true)
  })

  it('keeps the ECharts registrations out of tree-shaking', () => {
    // echartsSetup registers charts by a module-level use([...]): without a sideEffects entry, production builds drop it.
    const pkg = JSON.parse(readFileSync(resolve(import.meta.dirname, '../package.json'), 'utf8')) as { sideEffects: string[] }
    expect(pkg.sideEffects).toContain('./src/dashboards/charts/echartsSetup.ts')
    expect(pkg.sideEffects.some((p) => p.startsWith('./dist/') && p.includes('echartsSetup'))).toBe(true)
  })
})
