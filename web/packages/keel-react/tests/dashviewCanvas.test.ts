import { MantineProvider } from '@mantine/core'
import { createElement } from 'react'
import { renderToString } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { DashboardCanvas } from '../src/dashboards/view/DashboardCanvas'
import { approxRange, fromRglLayout, isRelativeRange, layoutChanged, sectionOpen, stackedHeight, stackedOrder, toRglLayout } from '../src/dashboards/view/layout'
import { parseViewerSearch, viewerSearch } from '../src/dashboards/view/urlState'
import { effectiveValues, initialSelection, ALL } from '../src/dashboards/view/VariablesBar'
import { rangeLabel, refreshLabel, timeText } from '../src/dashboards/view/TimeRangeControl'
import { csvFileName } from '../src/dashboards/view/DataTableModal'
import { DASHBOARD_SCHEMA, type DashboardDoc } from '../src/dashboards/model/doc'

const items = [
  { element: 'c', x: 12, y: 0, w: 12, h: 6 },
  { element: 'a', x: 0, y: 0, w: 12, h: 6 },
  { element: 'd', x: 0, y: 14, w: 24, h: 30 },
  { element: 'b', x: 0, y: 6, w: 8, h: 1 },
]

describe('canvas layout', () => {
  it('stacks widgets on phones in reading order (y, then x) with bounded heights', () => {
    expect(stackedOrder(items).map((i) => i.element)).toEqual(['a', 'c', 'b', 'd'])
    expect(stackedHeight(items[3]!)).toBe(120)
    expect(stackedHeight(items[2]!)).toBe(360)
  })

  it('converts to react-grid-layout items (clamped) and back; detects real changes only', () => {
    const rgl = toRglLayout([{ element: 'x', x: 20, y: -1, w: 10, h: 1 }])
    expect(rgl).toEqual([{ i: 'x', x: 14, y: 0, w: 10, h: 2, minW: 2, minH: 2 }])
    const back = fromRglLayout(toRglLayout(items))
    expect(layoutChanged(items, back)).toBe(true) // b was 1 row high: clamped to 2
    expect(layoutChanged(back, fromRglLayout(toRglLayout(back)))).toBe(false)
  })

  it('opens untitled sections always and titled ones per their collapsed flag and toggles', () => {
    expect(sectionOpen({ id: 's', items: [], collapsed: true }, new Set())).toBe(true)
    expect(sectionOpen({ id: 's', title: 'Energy', items: [], collapsed: true }, new Set())).toBe(false)
    expect(sectionOpen({ id: 's', title: 'Energy', items: [], collapsed: true }, new Set(['s']))).toBe(true)
  })

  it('approximates relative ranges for display', () => {
    const now = Date.UTC(2026, 11, 7, 12)
    expect(approxRange({ from: 'now-6h' }, now)).toEqual({ from: now - 6 * 3600e3, to: now })
    expect(approxRange({ from: '2026-12-01T00:00:00Z', to: '2026-12-02T00:00:00Z' }, now)).toEqual({ from: Date.UTC(2026, 11, 1), to: Date.UTC(2026, 11, 2) })
    expect(approxRange({ from: 'thisShift' }, now)).toEqual({ from: now - 86400e3, to: now })
    expect(isRelativeRange({ from: 'now-1h', to: 'now' })).toBe(true)
    expect(isRelativeRange({ from: '2026-12-01T00:00:00Z', to: '2026-12-02T00:00:00Z' })).toBe(false)
  })

  it('renders the canvas shell (widgets mount after measuring)', () => {
    const doc: DashboardDoc = {
      schema: DASHBOARD_SCHEMA, title: 'Plant', time: { from: 'now-6h' }, elements: { a: { type: 'markdown', options: { content: 'Hi' } } },
      layout: { kind: 'grid', sections: [{ id: 'main', items: [{ element: 'a', x: 0, y: 0, w: 6, h: 4 }] }] },
    }
    const html = renderToString(createElement(MantineProvider, null, createElement(DashboardCanvas, { doc, kiosk: true })))
    expect(html).toContain('keel-dash-canvas')
    expect(html).toContain('data-kiosk="true"')
  })
})

describe('viewer state', () => {
  it('parses and writes the URL state (bounded, other params kept)', () => {
    const s = parseViewerSearch('?from=now-24h&to=now&var-machine=m1&var-machine=m2&var-bad%3B=x&refresh=30&kiosk&tab=1')
    expect(s).toEqual({ from: 'now-24h', to: 'now', zone: undefined, refresh: 30, variables: { machine: ['m1', 'm2'] }, kiosk: true })
    expect(parseViewerSearch('?from=%3Cscript%3E').from).toBeUndefined()
    expect(viewerSearch({ from: 'today', variables: { line: ['L1'] }, kiosk: false }, '?tab=1&from=x')).toBe('?tab=1&from=today&var-line=L1')
  })

  it('resolves variable selections (defaults, All, unknown ids)', () => {
    const v = { kind: 'object' as const, name: 'machine', entity: 'Demo.Machine', multi: true, default: 'first' as const }
    expect(initialSelection(v, undefined, ['m1', 'm2'])).toEqual(['m1'])
    expect(initialSelection(v, ['m2'], ['m1', 'm2'])).toEqual(['m2'])
    expect(initialSelection({ ...v, default: 'all' }, undefined, null)).toEqual([ALL])
    expect(effectiveValues([ALL], ['m1'])).toEqual(['$__all'])
    expect(effectiveValues(['m1', 'gone'], ['m1', 'm2'])).toEqual(['m1'])
    expect(initialSelection({ kind: 'choice', name: 'c', options: [{ value: 'x' }, { value: 'y' }] }, undefined, null)).toEqual(['x'])
  })

  it('labels time ranges, refresh choices and CSV files', () => {
    expect(rangeLabel('now-15m')).toBe('Last 15 minutes')
    expect(rangeLabel('thisShift')).toBe('Current shift')
    expect(rangeLabel('now-17m')).toBe('now-17m')
    expect(timeText({ from: 'today' }, 'UTC')).toBe('Today')
    expect(refreshLabel(0)).toBe('Off')
    expect(refreshLabel(300)).toBe('5m')
    expect(csvFileName('Line 1: output / day', 'A')).toBe('Line-1-output-day-A.csv')
  })
})

describe('UPlotChart', () => {
  it('mounts again once uPlot is loaded without calling the constructor as a state initializer', async () => {
    const { UPlotChart, setUPlotModule } = await import('../src/dashboards/charts/UPlotChart')
    const { createElement } = await import('react')
    const { renderToString } = await import('react-dom/server')
    let calls = 0
    // uPlot is a function: useState(module) would invoke it with no options ("reading 'mode'" on a re-mount, e.g. entering edit mode).
    const fake = function FakeUPlot() { calls++ } as unknown as Parameters<typeof setUPlotModule>[0]
    setUPlotModule(fake)
    try {
      const spec = { series: [], axes: [], zone: 'UTC', tooltip: 'all', stacked: false, theme: { scheme: 'light', text: '#000' } } as never
      const html = renderToString(createElement(UPlotChart, { spec, data: [[]], width: 100, height: 50, ariaLabel: 'chart' }))
      expect(html).toContain('keel-dash-uplot')
      expect(calls).toBe(0)
    } finally {
      setUPlotModule(null)
    }
  })
})
