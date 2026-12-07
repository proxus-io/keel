// Gauge: radial gauges (ECharts) with the value arc in its threshold color and the threshold bands as an outer arc; one dial per
// series, side by side.

import type { EChartsCoreOption } from 'echarts/core'
import { EChart } from '../charts/EChart'
import { useChartTheme, withAlpha, type ChartTheme } from '../charts/chartTheme'
import { valueItems, type OkResult } from '../data/frames'
import { themeColor, themeTextColor } from '../format/colors'
import { displayText, formatDisplay } from '../format/display'
import { localText, thresholdStep } from '../format/fieldConfig'
import type { FieldDefaults } from '../model/doc'
import type { WidgetRenderProps } from '../registry'
import { seriesDisplay } from './seriesFormat'
import { optionsOf, type GaugeOptions } from './widgetOptions'

/** Threshold bands as gauge axis stops ([fraction 0–1, color]), clamped to min..max. */
export const gaugeStops = (config: FieldDefaults, min: number, max: number, resolve: (css: string) => string, fallback: string): [number, string][] => {
  const steps = [...(config.thresholds ?? [])].sort((a, b) => (a.value ?? -Infinity) - (b.value ?? -Infinity))
  if (steps.length === 0) return [[1, fallback]]
  const span = max - min || 1
  const stops: [number, string][] = []
  steps.forEach((s, i) => {
    const next = steps[i + 1]
    const end = next?.value === null || next?.value === undefined ? 1 : Math.min(1, Math.max(0, (next.value - min) / span))
    stops.push([end, resolve(themeColor(s.color))])
  })
  return stops.filter(([f], i) => i === stops.length - 1 || f > 0)
}

export const gaugeOption = (
  dials: { label: string; value: number | null; config: FieldDefaults; text: string }[],
  o: GaugeOptions,
  theme: ChartTheme,
  size: { width: number; height: number },
): EChartsCoreOption => {
  const n = dials.length
  const cell = size.width / n
  const radius = Math.max(20, Math.min(cell * 0.45, size.height * 0.62))
  return {
    animationDuration: 400,
    animationDurationUpdate: 300,
    aria: { enabled: true },
    series: dials.map((d, i) => {
      const min = d.config.min ?? 0
      const max = d.config.max ?? (d.value !== null && d.value > 100 ? Math.pow(10, Math.ceil(Math.log10(d.value))) : 100)
      const step = thresholdStep(d.value, d.config.thresholds)
      const color = step ? theme.resolve(themeColor(step.color)) : (theme.series[0] ?? theme.text)
      const textColor = step ? theme.resolve(themeTextColor(step.color)) : theme.text
      const stops = gaugeStops(d.config, min, max, theme.resolve, withAlpha(theme.grid, 1))
      const width = Math.max(6, radius * 0.16)
      return {
        type: 'gauge',
        center: [`${((i + 0.5) / n) * 100}%`, '58%'],
        radius,
        min,
        max,
        startAngle: 210,
        endAngle: -30,
        progress: { show: true, width, roundCap: true, itemStyle: { color } },
        axisLine: {
          roundCap: true,
          lineStyle: { width, color: o.showThresholdArcs && (d.config.thresholds?.length ?? 0) > 1 ? stops.map(([f, c]) => [f, withAlpha(c, 0.28)]) : [[1, withAlpha(theme.grid, 1)]] },
        },
        pointer: { show: false },
        anchor: { show: false },
        axisTick: { show: false },
        splitLine: { show: o.showTicks, length: width * 0.6, distance: -width * 1.6, lineStyle: { color: theme.dimmed, width: 1 } },
        axisLabel: { show: o.showTicks, distance: width * 1.8, color: theme.dimmed, fontSize: Math.max(9, theme.fontSize - 1) },
        title: { show: n > 1 || !!d.label, offsetCenter: [0, '62%'], color: theme.dimmed, fontSize: Math.max(11, radius * 0.13), overflow: 'truncate', width: cell * 0.9 },
        detail: {
          valueAnimation: false,
          offsetCenter: [0, '8%'],
          fontSize: Math.max(14, radius * 0.36),
          fontWeight: 700,
          fontFamily: theme.fontFamily,
          color: textColor,
          formatter: () => d.text,
        },
        data: [{ value: d.value ?? min, name: d.label }],
      }
    }),
  }
}

export function GaugeBody({ widget, ok, width, height }: WidgetRenderProps & { ok: OkResult[] }) {
  const o = optionsOf('gauge', widget)
  const theme = useChartTheme()
  const items = valueItems(ok, o.reduce).slice(0, 8)
  const dials = items.map((item) => {
    const d = seriesDisplay(widget, item.ref, item.field, 0, theme)
    return { label: items.length > 1 ? d.label || item.label : '', value: item.value, config: d.config, text: displayText(formatDisplay(item.value, d.config)) }
  })
  const label = `${localText(widget.title)} ${dials.map((d) => `${d.label} ${d.text}`).join(', ')}`.trim()
  return <EChart option={gaugeOption(dials, o, theme, { width, height })} width={width} height={height} ariaLabel={label} />
}
