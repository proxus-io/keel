// Time series: lines / areas / bars / points over time from one or more queries (uPlot), stacking, threshold lines or areas,
// legend list or table with calcs, tooltip, brush-to-zoom (dashboard time), live points appended by the frame.

import { useState } from 'react'
import { effectiveZone } from '../../i18n/zone'
import { layoutAxes } from '../charts/axes'
import { useChartTheme } from '../charts/chartTheme'
import { SeriesLegend, type LegendEntry } from '../charts/SeriesLegend'
import { UPlotChart } from '../charts/UPlotChart'
import type { ChartSeriesSpec } from '../charts/uplotOptions'
import { alignSeries, reduceValues, stackColumns, timeSeriesOf, type OkResult } from '../data/frames'
import { quantityText } from '../format/units'
import type { WidgetRenderProps } from '../registry'
import { localText } from '../format/fieldConfig'
import { resolvedThresholds, seriesDisplay } from './seriesFormat'
import { optionsOf, type LegendCalc } from './widgetOptions'
import { WidgetEmpty } from './WidgetState'

const LIST_ROW = 22
/** Rendered height of a legend table row and of its header (xs text, 2 px padding, border). */
const TABLE_ROW = 26

/** Rows of the wrapping legend list: items measured from their text (swatch, gaps, calc values), wrapped like the flex box. */
export const listRows = (entries: readonly Pick<LegendEntry, 'label' | 'calcs'>[], width: number, fontSize: number): number => {
  let rows = entries.length > 0 ? 1 : 0
  let used = 0
  for (const e of entries) {
    const text = e.label.length + Object.values(e.calcs).reduce((n, v) => n + v.length + 1, 0)
    const w = Math.min(width, text * fontSize * 0.6 + 30)
    if (used > 0 && used + w > width) {
      rows++
      used = 0
    }
    used += w
  }
  return rows
}

export function TimeseriesBody({ id, widget, ok, width, height, time, editing, onTimeChange }: WidgetRenderProps & { ok: OkResult[] }) {
  const o = optionsOf('timeseries', widget)
  const theme = useChartTheme()
  const [hidden, setHidden] = useState<ReadonlySet<string>>(() => new Set())
  const all = timeSeriesOf(ok)
  if (all.length === 0) return <WidgetEmpty />
  const displays = all.map((s, i) => seriesDisplay(widget, s.ref, s.field, i, theme))
  const shown = all.map((s, i) => ({ s, d: displays[i]! })).filter(({ s }) => !hidden.has(s.key))
  const aligned = alignSeries(shown.map(({ s }) => s))
  const ys = o.stacked ? stackColumns(aligned.ys) : aligned.ys
  const stacked = o.stacked && shown.length > 1
  const layout = layoutAxes(shown.map(({ d }) => ({
    unit: d.config.unit, placement: d.config.axisPlacement, min: d.config.min, max: d.config.max,
    softMin: d.config.axisSoftMin, softMax: d.config.axisSoftMax, color: d.color,
  })), stacked ? 'single' : o.axis)
  const axes = layout.axes.map((a) => ({ ...a, tick: (v: number) => quantityText(v, { unit: a.unit, compact: true }) }))
  const few = aligned.x.length > 0 && aligned.x.length < Math.max(8, width / 40)
  const series: ChartSeriesSpec[] = shown.map(({ d }, i) => ({
    label: d.label,
    color: d.color,
    style: o.style,
    interpolation: o.interpolation,
    lineWidth: o.lineWidth,
    fillOpacity: Math.min(1, Math.max(0, o.fillOpacity / 100)),
    showPoints: o.showPoints === 'auto' ? (few ? 'always' : 'never') : o.showPoints,
    format: d.format,
    scale: layout.scaleOf[i],
  }))

  const legendCalcs: LegendCalc[] = o.legend.mode === 'table' && o.legend.calcs.length === 0 ? ['last', 'min', 'max', 'mean'] : o.legend.calcs
  const entries: LegendEntry[] = all.map((s, i) => {
    const d = displays[i]!
    const calcs: Record<string, string> = {}
    for (const c of legendCalcs) {
      const v = reduceValues(s.values, c)
      calcs[c] = v === null ? '–' : d.format(v)
    }
    return { key: s.key, label: d.label, color: d.color, hidden: hidden.has(s.key), calcs }
  })
  const showLegend = o.legend.mode !== 'hidden' && (all.length > 1 || legendCalcs.length > 0)
  const right = showLegend && o.legend.placement === 'right' && width > 420
  const legendHeight = !showLegend || right ? 0 : o.legend.mode === 'table'
    ? Math.min(height * 0.45, TABLE_ROW + 4 + entries.length * TABLE_ROW)
    : Math.min(height * 0.35, LIST_ROW * listRows(entries, width, theme.fontSize) + 6)
  const legendWidth = right ? Math.min(Math.max(160, width * 0.32), 320) : 0
  const toggle = (key: string) => setHidden((h) => {
    const next = new Set(h)
    if (next.has(key)) next.delete(key)
    else if (next.size < all.length - 1) next.add(key)
    return next
  })
  const zone = effectiveZone(time.zone)
  const title = localText(widget.title)
  const zoom = !editing && onTimeChange
    ? (from: number, to: number) => onTimeChange({ from: new Date(from).toISOString(), to: new Date(to).toISOString() })
    : undefined

  return (
    <div className={right ? 'keel-dash-ts keel-dash-ts-right' : 'keel-dash-ts'} data-testid="keel-dash-timeseries">
      <UPlotChart
        spec={{
          series,
          zone,
          axes,
          tooltip: o.tooltip,
          thresholds: resolvedThresholds(widget, theme),
          stacked,
          theme,
          syncKey: 'keel-dashboard',
        }}
        data={[aligned.x, ...ys]}
        width={width - legendWidth}
        height={height - legendHeight}
        onZoom={zoom}
        ariaLabel={`${title || id}: ${entries.map((e) => `${e.label} ${e.calcs.last ?? ''}`).join(', ')}`}
      />
      {showLegend ? (
        <div style={right ? { width: legendWidth } : undefined}>
          <SeriesLegend entries={entries} mode={o.legend.mode === 'table' ? 'table' : 'list'} calcs={legendCalcs} onToggle={toggle}
            maxHeight={right ? height : legendHeight} />
        </div>
      ) : null}
    </div>
  )
}
