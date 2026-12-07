// Per-series display settings of a widget: resolved field config, label, color (palette / fixed / override) and formatter.

import type { DashboardWidget, FieldDefaults } from '../model/doc'
import type { FrameField } from '../model/wire'
import type { ChartTheme } from '../charts/chartTheme'
import { themeColor } from '../format/colors'
import { displayText, formatDisplay } from '../format/display'
import { fieldKeyOf, localText, resolveFieldConfig } from '../format/fieldConfig'
import { fieldLabel } from '../data/frames'

export interface SeriesDisplay {
  config: FieldDefaults
  label: string
  /** CSS color (theme variable). */
  css: string
  /** Resolved color for canvas charts. */
  color: string
  format: (value: number) => string
}

/** Display settings of the field `field` of query `ref` (index = palette position). */
export const seriesDisplay = (widget: DashboardWidget, ref: string, field: FrameField, index: number, theme: ChartTheme): SeriesDisplay => {
  const config = resolveFieldConfig(widget.fieldConfig, fieldKeyOf(ref, field), field)
  const color = config.color?.mode === 'fixed' && config.color.fixed ? theme.resolve(themeColor(config.color.fixed)) : (theme.series[index % theme.series.length] ?? theme.text)
  return {
    config,
    label: config.displayName ? localText(config.displayName) : fieldLabel(field),
    css: color,
    color,
    format: (v) => displayText(formatDisplay(v, config)),
  }
}

/** Threshold steps of the widget defaults resolved for canvas drawing (null when off or none). */
export const resolvedThresholds = (widget: DashboardWidget, theme: ChartTheme): { steps: { value: number | null; color: string }[]; style: 'line' | 'area' } | undefined => {
  const d = widget.fieldConfig?.defaults
  const style = d?.thresholdsStyle ?? 'off'
  if (!d?.thresholds?.length || style === 'off') return undefined
  const steps = [...d.thresholds].sort((a, b) => (a.value ?? -Infinity) - (b.value ?? -Infinity)).map((s) => ({ value: s.value, color: theme.resolve(themeColor(s.color)) }))
  return { steps, style }
}
