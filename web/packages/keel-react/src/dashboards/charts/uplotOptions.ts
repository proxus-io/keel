// uPlot options of dashboard time series: themed axes, line / area / bar / point series, stacking bands, threshold lines or
// areas, a DOM tooltip (no HTML injection: text nodes only) and brush-to-zoom.

import type uPlot from 'uplot'
import { currentFormatLocale } from '../../i18n/i18n'
import { axisRange, type AxisSpec } from './axes'
import type { ChartTheme } from './chartTheme'
import { mixColors, withAlpha } from './chartTheme'

export type SeriesStyle = 'line' | 'area' | 'bars' | 'points'
export type Interpolation = 'linear' | 'smooth' | 'step'

export interface ChartSeriesSpec {
  label: string
  /** Resolved CSS color. */
  color: string
  style: SeriesStyle
  interpolation: Interpolation
  lineWidth: number
  /** 0–1 (areas). */
  fillOpacity: number
  showPoints: 'auto' | 'always' | 'never'
  /** Formats a y value of this series (tooltip). */
  format: (value: number) => string
  /** Scale key of the series' y axis (default `y`). */
  scale?: string
}

/** A y axis with its tick text. */
export interface UPlotAxisSpec extends AxisSpec {
  tick: (value: number) => string
}

export interface UPlotSpec {
  series: ChartSeriesSpec[]
  /** IANA zone of the time axis and tooltip. */
  zone: string
  /** Y axes (at least one; the first is scale `y` and draws the grid). */
  axes: UPlotAxisSpec[]
  tooltip: 'single' | 'all' | 'hidden'
  /** Resolved threshold steps (ascending; first value null = base). */
  thresholds?: { steps: { value: number | null; color: string }[]; style: 'line' | 'area' }
  /** Bands between consecutive (cumulative) series. */
  stacked: boolean
  theme: ChartTheme
  /** Shared crosshair key (all charts of a dashboard). */
  syncKey?: string
}

const dateFormats = new Map<string, Intl.DateTimeFormat>()
const tooltipTime = (ms: number, zone: string): string => {
  const key = `${currentFormatLocale()}|${zone}`
  let f = dateFormats.get(key)
  if (!f) {
    try {
      f = new Intl.DateTimeFormat(currentFormatLocale(), { timeZone: zone, dateStyle: 'medium', timeStyle: 'medium' })
    } catch {
      f = new Intl.DateTimeFormat(currentFormatLocale(), { dateStyle: 'medium', timeStyle: 'medium' })
    }
    dateFormats.set(key, f)
  }
  return f.format(new Date(ms))
}

const pathsOf = (U: typeof uPlot, s: ChartSeriesSpec): uPlot.Series.PathBuilder | undefined => {
  if (s.style === 'bars') return U.paths.bars?.({ size: [0.7, 48], gap: 1 })
  if (s.style === 'points') return () => null
  if (s.interpolation === 'smooth') return U.paths.spline?.()
  if (s.interpolation === 'step') return U.paths.stepped?.({ align: 1 })
  return U.paths.linear?.()
}

const gradientFill = (color: string, opacity: number) => (u: uPlot): CanvasGradient | string => {
  const { top, height } = u.bbox
  if (!Number.isFinite(top) || height <= 0) return withAlpha(color, opacity)
  const g = u.ctx.createLinearGradient(0, top, 0, top + height)
  g.addColorStop(0, withAlpha(color, opacity))
  g.addColorStop(1, withAlpha(color, opacity * 0.1))
  return g
}

/** Threshold lines (dashed, per step) or tinted areas under the series. */
const thresholdsPlugin = (spec: NonNullable<UPlotSpec['thresholds']>): uPlot.Plugin => ({
  hooks: {
    drawClear: (u) => {
      const { ctx, bbox } = u
      const steps = spec.steps
      ctx.save()
      for (let i = 0; i < steps.length; i++) {
        const step = steps[i]!
        const next = steps[i + 1]
        if (spec.style === 'area') {
          const lo = step.value === null ? bbox.top + bbox.height : u.valToPos(step.value, 'y', true)
          const hi = next?.value === null || next?.value === undefined ? bbox.top : u.valToPos(next.value, 'y', true)
          const y0 = Math.max(bbox.top, Math.min(lo, hi))
          const y1 = Math.min(bbox.top + bbox.height, Math.max(lo, hi))
          if (y1 > y0) {
            ctx.fillStyle = withAlpha(step.color, 0.09)
            ctx.fillRect(bbox.left, y0, bbox.width, y1 - y0)
          }
        } else if (step.value !== null) {
          const y = Math.round(u.valToPos(step.value, 'y', true))
          if (y < bbox.top || y > bbox.top + bbox.height) continue
          ctx.strokeStyle = step.color
          ctx.lineWidth = Math.max(1, devicePixelRatioOf())
          ctx.setLineDash([6 * devicePixelRatioOf(), 4 * devicePixelRatioOf()])
          ctx.beginPath()
          ctx.moveTo(bbox.left, y)
          ctx.lineTo(bbox.left + bbox.width, y)
          ctx.stroke()
        }
      }
      ctx.restore()
    },
  },
})

const devicePixelRatioOf = () => (typeof devicePixelRatio === 'number' ? devicePixelRatio : 1)

/** Tooltip box inside the chart overlay; text nodes only. */
const tooltipPlugin = (spec: UPlotSpec): uPlot.Plugin => {
  let box: HTMLDivElement | null = null
  return {
    hooks: {
      init: (u) => {
        box = document.createElement('div')
        box.className = 'keel-dash-tooltip'
        box.setAttribute('role', 'presentation')
        box.style.display = 'none'
        u.over.appendChild(box)
        u.over.addEventListener('mouseleave', () => {
          if (box) box.style.display = 'none'
        })
      },
      setCursor: (u) => {
        if (!box) return
        const idx = u.cursor.idx
        const left = u.cursor.left ?? -1
        if (idx === null || idx === undefined || left < 0) {
          box.style.display = 'none'
          return
        }
        const x = u.data[0][idx]
        box.replaceChildren()
        const head = document.createElement('div')
        head.className = 'keel-dash-tooltip-time'
        head.textContent = x === undefined ? '' : tooltipTime(x, spec.zone)
        box.appendChild(head)
        const focused = spec.tooltip === 'single' ? closestSeries(u, idx) : -1
        spec.series.forEach((s, i) => {
          if (focused >= 0 && i !== focused) return
          const v = u.data[i + 1]?.[idx]
          const row = document.createElement('div')
          row.className = 'keel-dash-tooltip-row'
          const swatch = document.createElement('span')
          swatch.className = 'keel-dash-swatch'
          swatch.style.background = s.color
          const name = document.createElement('span')
          name.className = 'keel-dash-tooltip-name'
          name.textContent = s.label
          const value = document.createElement('span')
          value.className = 'keel-dash-tooltip-value'
          value.textContent = v === null || v === undefined ? '–' : s.format(v)
          row.append(swatch, name, value)
          box!.appendChild(row)
        })
        box.style.display = 'block'
        const width = box.offsetWidth
        const overWidth = u.over.clientWidth
        box.style.left = `${left + 14 + width > overWidth ? Math.max(0, left - width - 14) : left + 14}px`
        box.style.top = `${Math.max(0, Math.min((u.cursor.top ?? 0) - 10, u.over.clientHeight - box.offsetHeight))}px`
      },
    },
  }
}

const closestSeries = (u: uPlot, idx: number): number => {
  const top = u.cursor.top ?? 0
  let best = -1
  let dist = Infinity
  for (let i = 1; i < u.data.length; i++) {
    const v = u.data[i]?.[idx]
    if (v === null || v === undefined) continue
    const d = Math.abs(u.valToPos(v, u.series[i]?.scale ?? 'y') - top)
    if (d < dist) {
      dist = d
      best = i - 1
    }
  }
  return best
}

/** The uPlot options of a spec at a size; `onZoom` receives the brushed range (epoch ms). */
export const buildUPlotOptions = (
  U: typeof uPlot,
  spec: UPlotSpec,
  size: { width: number; height: number },
  onZoom?: (from: number, to: number) => void,
): uPlot.Options => {
  const { theme } = spec
  const font = `${theme.fontSize}px ${theme.fontFamily}`
  const axis = (extra: Partial<uPlot.Axis>): uPlot.Axis => ({
    stroke: theme.dimmed,
    font,
    grid: { stroke: theme.grid, width: 1 },
    ticks: { show: false },
    border: { show: false },
    ...extra,
  })
  const yAxes = spec.axes.length > 0 ? spec.axes : [{ scale: 'y', side: 'left' as const, show: true, color: null, tick: String }]
  const plugins: uPlot.Plugin[] = []
  if (spec.thresholds && spec.thresholds.steps.length > 0) plugins.push(thresholdsPlugin(spec.thresholds))
  if (spec.tooltip !== 'hidden' && typeof document !== 'undefined') plugins.push(tooltipPlugin(spec))
  return {
    width: Math.max(10, size.width),
    height: Math.max(10, size.height),
    ms: 1,
    tzDate: (ts) => U.tzDate(new Date(ts), spec.zone),
    legend: { show: false },
    padding: [8, yAxes.some((a) => a.show && a.side === 'right') ? 0 : 8, 0, 0],
    cursor: {
      drag: { x: !!onZoom, y: false, setScale: false },
      points: { size: 7, width: 2 },
      ...(spec.syncKey ? { sync: { key: spec.syncKey } } : {}),
    },
    focus: { alpha: 0.35 },
    scales: {
      x: { time: true },
      ...Object.fromEntries(yAxes.map((a) => [a.scale, { range: (_u: uPlot, min: number | null, max: number | null) => axisRange(a, min, max) }])),
    },
    axes: [
      axis({ space: 70 }),
      ...yAxes.map((a, i) => axis({
        scale: a.scale,
        show: a.show,
        side: a.side === 'right' ? 1 : 3,
        // An axis of one series takes its color, mixed toward the text color so the labels stay readable on both schemes.
        stroke: a.color ? mixColors(a.color, theme.text, 0.35) : theme.dimmed,
        grid: i === 0 ? { stroke: theme.grid, width: 1 } : { show: false },
        space: 36,
        values: (_u, splits) => splits.map((v) => a.tick(v)),
        size: (_u, values) => (values ? Math.max(...values.map((v) => v.length), 2) * theme.fontSize * 0.6 + 12 : 40),
      })),
    ],
    series: [
      {},
      ...spec.series.map((s): uPlot.Series => ({
        label: s.label,
        scale: s.scale ?? 'y',
        stroke: s.color,
        width: s.style === 'bars' ? 0 : s.lineWidth,
        fill: s.style === 'bars' ? withAlpha(s.color, 0.85) : s.style === 'area' || spec.stacked ? gradientFill(s.color, s.fillOpacity) : undefined,
        paths: pathsOf(U, s),
        points: { show: s.style === 'points' || s.showPoints === 'always' ? true : s.showPoints === 'never' ? false : undefined, size: s.style === 'points' ? 5 : 4, fill: s.color },
        spanGaps: false,
      })),
    ],
    bands: spec.stacked ? spec.series.slice(1).map((_, i) => ({ series: [i + 2, i + 1] as [number, number] })) : undefined,
    plugins,
    hooks: onZoom
      ? {
          setSelect: [
            (u) => {
              if (u.select.width < 4) return
              const from = u.posToVal(u.select.left, 'x')
              const to = u.posToVal(u.select.left + u.select.width, 'x')
              u.setSelect({ left: 0, top: 0, width: 0, height: 0 }, false)
              onZoom(Math.round(from), Math.round(to))
            },
          ],
        }
      : undefined,
  }
}
