// Bar gauge: one bar per series / object (DOM, no chart library): basic (threshold color), gradient (threshold colors along the
// bar) or LCD (lit segments); horizontal or vertical; value text in tabular numerals.

import { valueItems, type OkResult } from '../data/frames'
import { themeColor } from '../format/colors'
import { displayText, formatDisplay } from '../format/display'
import { thresholdStep } from '../format/fieldConfig'
import type { FieldDefaults } from '../model/doc'
import type { WidgetRenderProps } from '../registry'
import { useChartTheme } from '../charts/chartTheme'
import { seriesDisplay } from './seriesFormat'
import { optionsOf, type BarGaugeOptions } from './widgetOptions'

/** Fill share 0–1 of a value between min and max. */
export const fillRatio = (value: number | null, min: number, max: number): number =>
  value === null || max <= min ? 0 : Math.min(1, Math.max(0, (value - min) / (max - min)))

/** CSS gradient through the threshold colors at their positions (gradient mode). */
const thresholdGradient = (config: FieldDefaults, min: number, max: number, vertical: boolean, fallback: string): string => {
  const steps = [...(config.thresholds ?? [])].sort((a, b) => (a.value ?? -Infinity) - (b.value ?? -Infinity))
  if (steps.length === 0) return fallback
  const stops = steps.map((s) => `${themeColor(s.color)} ${s.value === null ? 0 : Math.round(fillRatio(s.value, min, max) * 100)}%`)
  return `linear-gradient(${vertical ? 'to top' : 'to right'}, ${stops.join(', ')})`
}

function Bar({ ratio, color, gradient, mode, vertical, segments, segmentColor, showUnfilled }: {
  ratio: number
  color: string
  gradient: string
  mode: BarGaugeOptions['mode']
  vertical: boolean
  segments: number
  segmentColor: (at: number) => string
  showUnfilled: boolean
}) {
  if (mode === 'lcd') {
    return (
      <div className="keel-dash-lcd" data-vertical={vertical || undefined} data-unfilled={showUnfilled || undefined}>
        {Array.from({ length: segments }, (_, i) => {
          const at = (i + 0.5) / segments
          const on = at <= ratio
          return <span key={i} className="keel-dash-lcd-cell" data-on={on || undefined} style={{ background: segmentColor(at) }} />
        })}
      </div>
    )
  }
  const size = `${(ratio * 100).toFixed(2)}%`
  const fill = mode === 'gradient'
    ? { backgroundImage: gradient, backgroundSize: vertical ? `100% ${ratio > 0 ? (100 / ratio).toFixed(2) : 100}%` : `${ratio > 0 ? (100 / ratio).toFixed(2) : 100}% 100%`, backgroundPosition: vertical ? 'bottom' : 'left' }
    : { background: color }
  return (
    <div className="keel-dash-bar-track" data-vertical={vertical || undefined} data-unfilled={showUnfilled || undefined}>
      <div className="keel-dash-bar-fill" style={vertical ? { height: size, ...fill } : { width: size, ...fill }} />
    </div>
  )
}

export function BarGaugeBody({ widget, ok, width, height }: WidgetRenderProps & { ok: OkResult[] }) {
  const o = optionsOf('bargauge', widget)
  const theme = useChartTheme()
  let items = valueItems(ok, o.reduce).slice(0, 100)
  if (o.sort !== 'none') items = [...items].sort((a, b) => ((a.value ?? -Infinity) - (b.value ?? -Infinity)) * (o.sort === 'asc' ? 1 : -1))
  const vertical = o.orientation === 'vertical'
  const extent = vertical ? width / Math.max(1, items.length) : height / Math.max(1, items.length)
  const segments = Math.max(6, Math.min(40, Math.floor((vertical ? height * 0.7 : width * 0.6) / 12)))
  const allNumbers = items.map((i) => i.value).filter((v): v is number => v !== null)
  const autoMax = allNumbers.length ? Math.max(...allNumbers, 0) : 1
  return (
    <div className="keel-dash-bargauge" data-vertical={vertical || undefined} data-dense={extent < 34 || undefined} data-testid="keel-dash-bargauge">
      {items.map((item, i) => {
        const d = seriesDisplay(widget, item.ref, item.field, i, theme)
        const min = d.config.min ?? 0
        const max = d.config.max ?? (autoMax > min ? autoMax : min + 1)
        const shown = formatDisplay(item.value, d.config)
        const step = thresholdStep(item.value, d.config.thresholds)
        const color = step ? themeColor(step.color) : d.css
        const ratio = fillRatio(item.value, min, max)
        const label = d.config.displayName ? d.label : d.label === item.field.name || items.length > 1 ? item.label || d.label : d.label
        return (
          <div key={item.key} className="keel-dash-bargauge-row" data-testid="keel-dash-bargauge-row" aria-label={`${label}: ${displayText(shown)}`} role="meter"
            aria-valuemin={min} aria-valuemax={max} aria-valuenow={item.value ?? undefined}>
            <span className="keel-dash-bargauge-label" title={label}>{label}</span>
            <Bar ratio={ratio} color={color} gradient={thresholdGradient(d.config, min, max, vertical, color)} mode={o.mode} vertical={vertical} segments={segments}
              showUnfilled={o.showUnfilled}
              segmentColor={(at) => {
                const s = thresholdStep(min + at * (max - min), d.config.thresholds)
                return s ? themeColor(s.color) : d.css
              }} />
            <span className="keel-dash-bargauge-value keel-dash-num" style={{ color: shown.color }}>
              {shown.text}{shown.suffix ? <small> {shown.suffix}</small> : null}
            </span>
          </div>
        )
      })}
    </div>
  )
}
