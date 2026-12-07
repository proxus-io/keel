// State timeline: one row per series / object, consecutive equal states merged into colored bands (value mappings or
// thresholds), state text inside wide bands; ECharts custom series on a time axis.

import type { EChartsCoreOption } from 'echarts/core'
import { effectiveZone } from '../../i18n/zone'
import { EChart } from '../charts/EChart'
import { useChartTheme, type ChartTheme } from '../charts/chartTheme'
import { fieldLabel, timeFieldOf, type FrameValue, type OkResult } from '../data/frames'
import { themeColor } from '../format/colors'
import { displayText, formatDisplay } from '../format/display'
import { fieldKeyOf, localText, resolveFieldConfig } from '../format/fieldConfig'
import type { DashboardWidget } from '../model/doc'
import type { WidgetRenderProps } from '../registry'
import { optionsOf } from './widgetOptions'
import { WidgetEmpty } from './WidgetState'

export interface StateSegment {
  row: number
  start: number
  end: number
  text: string
  /** Color token / CSS (unresolved). */
  color: string | undefined
}

/** Rows and merged segments of the time frames (a segment lasts until the next point, the last one until `end`). */
export const stateSegments = (widget: DashboardWidget, results: readonly OkResult[], end: number, merge = true): { rows: string[]; segments: StateSegment[] } => {
  const rows: string[] = []
  const segments: StateSegment[] = []
  for (const r of results) {
    const time = timeFieldOf(r.frame)
    if (!time) continue
    const times = time.values as (number | null)[]
    for (const f of r.frame.fields) {
      if (f === time) continue
      const config = resolveFieldConfig(widget.fieldConfig, fieldKeyOf(r.ref, f), f)
      const row = rows.length
      rows.push(config.displayName ? localText(config.displayName) : fieldLabel(f))
      let current: StateSegment | null = null
      times.forEach((t, i) => {
        if (t === null) return
        const value = (f.values[i] ?? null) as FrameValue
        const shown = formatDisplay(value, config)
        const text = displayText(shown)
        const next = times.slice(i + 1).find((x): x is number => x !== null) ?? end
        if (current && merge && current.text === text) {
          current.end = next
          return
        }
        if (value === null) {
          current = null
          return
        }
        current = { row, start: t, end: next, text, color: shown.token }
        segments.push(current)
      })
    }
  }
  return { rows, segments }
}

export const stateTimelineOption = (rows: string[], segments: StateSegment[], theme: ChartTheme, range: { from: number; to: number }, showValues: boolean, rowHeight: number, zone: string): EChartsCoreOption => {
  const palette = new Map<string, string>()
  const colorOf = (s: StateSegment) => {
    if (s.color) return theme.resolve(themeColor(s.color))
    if (!palette.has(s.text)) palette.set(s.text, theme.series[palette.size % theme.series.length] ?? theme.text)
    return palette.get(s.text)!
  }
  const timeLabel = new Intl.DateTimeFormat(undefined, { timeZone: zone, hour: '2-digit', minute: '2-digit' })
  return {
    animation: false,
    aria: { enabled: true },
    grid: { left: 8, right: 12, top: 6, bottom: 22, containLabel: true },
    tooltip: {
      trigger: 'item',
      backgroundColor: theme.surface,
      borderColor: theme.border,
      textStyle: { color: theme.text, fontSize: theme.fontSize },
      formatter: (p: { data?: { value?: unknown[] } }) => {
        const v = p.data?.value as [number, number, number, string] | undefined
        if (!v) return ''
        const fmt = new Intl.DateTimeFormat(undefined, { timeZone: zone, dateStyle: 'short', timeStyle: 'medium' })
        const esc = (s: string) => s.replace(/[&<>"]/g, (c) => `&#${c.charCodeAt(0)};`)
        return `<b>${esc(rows[v[0]] ?? '')}</b><br/>${esc(v[3])}<br/>${esc(fmt.format(v[1]))} – ${esc(fmt.format(v[2]))}`
      },
    },
    xAxis: {
      type: 'time', min: range.from, max: range.to,
      axisLabel: { color: theme.dimmed, fontSize: theme.fontSize, formatter: (v: number) => timeLabel.format(v), hideOverlap: true },
      axisLine: { lineStyle: { color: theme.border } }, splitLine: { show: false },
    },
    yAxis: {
      type: 'category', data: rows, inverse: true,
      axisLabel: { color: theme.text, fontSize: theme.fontSize, width: 140, overflow: 'truncate' },
      axisLine: { show: false }, axisTick: { show: false },
    },
    series: [{
      type: 'custom',
      encode: { x: [1, 2], y: 0 },
      renderItem: (_params: unknown, api: { value: (i: number) => number; coord: (v: number[]) => number[]; size: (v: number[]) => number[] }) => {
        const row = api.value(0)
        const start = api.coord([api.value(1), row])
        const end = api.coord([api.value(2), row])
        const h = (api.size([0, 1])[1] ?? 20) * rowHeight
        const x = start[0] ?? 0
        const w = Math.max(1, (end[0] ?? 0) - x)
        const y = (start[1] ?? 0) - h / 2
        const seg = segments[(_params as { dataIndex: number }).dataIndex]
        const color = seg ? colorOf(seg) : theme.text
        const children: unknown[] = [{ type: 'rect', shape: { x, y, width: w, height: h, r: 2 }, style: { fill: color } }]
        if (showValues && seg && w > seg.text.length * 7 + 8) {
          children.push({ type: 'text', style: { x: x + 6, y: y + h / 2, text: seg.text, fill: '#fff', fontSize: theme.fontSize, verticalAlign: 'middle', fontWeight: 600 } })
        }
        return { type: 'group', children }
      },
      data: segments.map((s) => ({ value: [s.row, s.start, s.end, s.text] })),
    }],
  }
}

export function StateTimelineBody({ widget, ok, width, height, time }: WidgetRenderProps & { ok: OkResult[] }) {
  const o = optionsOf('statetimeline', widget)
  const theme = useChartTheme()
  const range = { from: Date.parse(time.from), to: Date.parse(time.to) }
  const { rows, segments } = stateSegments(widget, ok, range.to, o.mergeValues)
  if (rows.length === 0) return <WidgetEmpty />
  const label = `${localText(widget.title)}: ${rows.join(', ')}`
  return <EChart option={stateTimelineOption(rows, segments, theme, range, o.showValues, o.rowHeight, effectiveZone(time.zone))} width={width} height={height} ariaLabel={label} />
}
