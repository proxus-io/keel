// Gauge: radial gauges (ECharts): a neutral track with the value arc in its threshold color, the threshold bands as a thin outer
// band, the value (unit smaller) just below the arc center and small min / max labels under the arc ends; one dial per series.

import type { EChartsCoreOption } from 'echarts/core'
import { EChart } from '../charts/EChart'
import { useChartTheme, withAlpha, type ChartTheme } from '../charts/chartTheme'
import { valueItems, type OkResult } from '../data/frames'
import { themeColor, themeTextColor } from '../format/colors'
import { displayText, formatDisplay } from '../format/display'
import { localText, thresholdStep } from '../format/fieldConfig'
import { quantityText } from '../format/units'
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

const half = (v: number) => Math.round(v * 2) / 2

/** Rich-text safe (ECharts rich markup uses braces and pipes). */
const plain = (s: string) => s.replace(/[{}|]/g, '')

export interface GaugeDial {
  label: string
  value: number | null
  config: FieldDefaults
  /** Formatted number and its unit (shown smaller). */
  text: string
  suffix?: string
  /** Formats the min / max labels. */
  format?: (v: number) => string
}

/**
 * Geometry of one dial in a cell: a 240° arc whose ends sit at 0.5 r below the center, so the dial is 1.5 r tall plus the min / max
 * labels (and the name with several dials). Exported for tests.
 */
export const gaugeGeometry = (cell: number, height: number, labelSize: number, titled: boolean) => {
  const bottom = labelSize + 6 + (titled ? labelSize + 8 : 0)
  const r = Math.max(18, Math.min((cell - 12) / 2, (height - 10 - bottom) / 1.5))
  const width = Math.min(28, Math.max(4, r * 0.15))
  const band = half(Math.max(2, width * 0.25))
  const top = Math.max(4, (height - (1.5 * r + bottom)) / 2)
  return { r, width, band, cy: top + r, bottom }
}

export const gaugeOption = (dials: GaugeDial[], o: GaugeOptions, theme: ChartTheme, size: { width: number; height: number }): EChartsCoreOption => {
  const n = Math.max(1, dials.length)
  const cell = size.width / n
  const titled = dials.some((d) => !!d.label)
  const labelSize = Math.max(9, Math.round(theme.fontSize * 0.9))
  const g = gaugeGeometry(cell, size.height, labelSize, titled)
  const series: Record<string, unknown>[] = []
  const graphic: Record<string, unknown>[] = []
  dials.forEach((d, i) => {
    const min = d.config.min ?? 0
    const max = d.config.max ?? (d.value !== null && d.value > 100 ? Math.pow(10, Math.ceil(Math.log10(d.value))) : 100)
    const step = thresholdStep(d.value, d.config.thresholds)
    const color = step ? theme.resolve(themeColor(step.color)) : (theme.series[0] ?? theme.text)
    const textColor = step ? theme.resolve(themeTextColor(step.color)) : theme.text
    const cx = cell * (i + 0.5)
    const banded = o.showThresholdArcs && (d.config.thresholds?.length ?? 0) > 1
    // The value arc sits inside a thin threshold band (when shown).
    const inner = banded ? g.r - g.band - Math.max(2, g.band) : g.r
    const valueChars = Math.max(2, d.text.length + (d.suffix ? d.suffix.length * 0.5 + 0.5 : 0))
    const fontSize = Math.max(12, Math.min(inner * 0.42, ((inner - g.width) * 1.6) / (valueChars * 0.6)))
    const common = { type: 'gauge', center: [cx, g.cy], min, max, startAngle: 210, endAngle: -30, pointer: { show: false }, anchor: { show: false }, axisTick: { show: false } }
    series.push({
      ...common,
      radius: inner,
      progress: { show: true, width: g.width, roundCap: true, itemStyle: { color } },
      axisLine: { roundCap: true, lineStyle: { width: g.width, color: [[1, theme.track]] } },
      splitLine: { show: o.showTicks, length: g.width * 0.5, distance: 2, lineStyle: { color: theme.grid, width: 1 } },
      axisLabel: { show: o.showTicks && inner > 50, distance: g.width + 6, color: theme.dimmed, fontSize: labelSize },
      title: d.label
        ? { show: true, offsetCenter: [0, 0.5 * g.r + g.width / 2 + labelSize + 10], color: theme.dimmed, fontSize: labelSize + 1, overflow: 'truncate', width: cell * 0.9 }
        : { show: false },
      detail: {
        valueAnimation: false,
        offsetCenter: [0, inner * 0.1],
        formatter: () => `{v|${plain(d.text)}}${d.suffix ? `{u| ${plain(d.suffix)}}` : ''}`,
        rich: {
          v: { fontSize, fontWeight: 700, fontFamily: theme.fontFamily, color: textColor, lineHeight: fontSize * 1.1 },
          u: { fontSize: Math.max(10, fontSize * 0.42), fontWeight: 600, fontFamily: theme.fontFamily, color: theme.dimmed, padding: [0, 0, fontSize * 0.08, 0] },
        },
      },
      data: [{ value: Math.min(max, Math.max(min, d.value ?? min)), name: d.label }],
    })
    if (banded) {
      const stops = gaugeStops(d.config, min, max, theme.resolve, theme.track)
      series.push({
        ...common,
        radius: g.r,
        silent: true,
        progress: { show: false },
        axisLine: { roundCap: false, lineStyle: { width: g.band, color: stops.map(([f, c]) => [f, withAlpha(c, 0.55)]) } },
        splitLine: { show: false },
        axisLabel: { show: false },
        title: { show: false },
        detail: { show: false },
        data: [{ value: min }],
      })
    }
    if (!o.showTicks && g.r >= 34) {
      const fmt = d.format ?? ((v: number) => String(v))
      const y = g.cy + 0.5 * g.r + g.width / 2 + 3
      for (const [v, x] of [[min, cx - 0.866 * inner], [max, cx + 0.866 * inner]] as const) {
        graphic.push({ type: 'text', x, y, silent: true, style: { text: fmt(v), fill: theme.dimmed, fontSize: labelSize, fontFamily: theme.fontFamily, align: 'center', verticalAlign: 'top' } })
      }
    }
  })
  return { animationDuration: 400, animationDurationUpdate: 300, aria: { enabled: true }, series, graphic }
}

export function GaugeBody({ widget, ok, width, height }: WidgetRenderProps & { ok: OkResult[] }) {
  const o = optionsOf('gauge', widget)
  const theme = useChartTheme()
  const items = valueItems(ok, o.reduce).slice(0, 8)
  const dials = items.map((item) => {
    const d = seriesDisplay(widget, item.ref, item.field, 0, theme)
    const shown = formatDisplay(item.value, d.config)
    return {
      label: items.length > 1 ? d.label || item.label : '', value: item.value, config: d.config, text: shown.text, suffix: shown.suffix,
      format: (v: number) => quantityText(v, { unit: d.config.unit, compact: true }),
    }
  })
  const label = `${localText(widget.title)} ${dials.map((d) => `${d.label} ${displayText({ text: d.text, suffix: d.suffix, numeric: null })}`).join(', ')}`.trim()
  return <EChart option={gaugeOption(dials, o, theme, { width, height })} width={width} height={height} ariaLabel={label} />
}
