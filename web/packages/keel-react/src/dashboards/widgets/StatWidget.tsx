// Stat: a big value per series (reduced), colored by thresholds, with a canvas sparkline and the change vs the previous period
// (▲ / ▼ %). Several series tile the widget area.

import { Text } from '@mantine/core'
import { IconArrowDownRight, IconArrowUpRight, IconMinus } from '@tabler/icons-react'
import { t } from '../../i18n/i18n'
import { useChartTheme, withAlpha } from '../charts/chartTheme'
import { MiniSpark } from '../charts/MiniSpark'
import { valueItems, type OkResult, type ValueItem } from '../data/frames'
import { themeColor } from '../format/colors'
import { readableFill } from '../format/contrast'
import { displayText, formatDisplay } from '../format/display'
import { localText } from '../format/fieldConfig'
import { percentChangeText } from '../format/units'
import type { WidgetRenderProps } from '../registry'
import { seriesDisplay } from './seriesFormat'
import { optionsOf, type StatOptions } from './widgetOptions'

/** Relative change vs the previous value (null when either is missing or the previous is 0). */
export const changeRatio = (value: number | null, previous: number | null | undefined): number | null =>
  value === null || previous === null || previous === undefined || previous === 0 ? null : (value - previous) / Math.abs(previous)

/** Grid of n tiles in a box: columns × rows closest to the box's aspect ratio. */
export const tileGrid = (n: number, width: number, height: number): { cols: number; rows: number } => {
  let best = { cols: 1, rows: n, score: Infinity }
  for (let cols = 1; cols <= n; cols++) {
    const rows = Math.ceil(n / cols)
    const ratio = width / cols / (height / rows)
    const score = Math.abs(Math.log(ratio / 1.6)) + (cols * rows - n) * 0.05
    if (score < best.score) best = { cols, rows, score }
  }
  return { cols: best.cols, rows: best.rows }
}

function StatTile({ item, previous, o, width, height, color, widget, showName }: {
  item: ValueItem
  previous: number | null | undefined
  o: StatOptions
  width: number
  height: number
  color: string
  widget: WidgetRenderProps['widget']
  showName: boolean
}) {
  const theme = useChartTheme()
  const d = seriesDisplay(widget, item.ref, item.field, 0, theme)
  const shown = formatDisplay(item.value, d.config)
  const token = o.colorMode === 'none' ? undefined : shown.token
  // Background mode: the resolved fill, darkened when white text would miss AA contrast.
  const fill = o.colorMode === 'background' && token ? readableFill(theme.resolve(themeColor(token))) : undefined
  const background = fill?.background
  const valueColor = fill ? fill.text : o.colorMode === 'value' ? shown.color : undefined
  const change = o.showDelta ? changeRatio(item.value, previous) : null
  const good = change === null || change === 0 ? null : (change > 0) !== o.deltaInverted
  const sparkHeight = o.graph === 'area' && item.spark && item.spark.length > 1 && height > 90 ? Math.round(height * 0.32) : 0
  const nameSize = Math.max(11, Math.min(16, height * 0.1))
  const valueChars = displayText(shown).length + (shown.suffix ? 1 : 0)
  const valueSize = Math.max(14, Math.min((height - sparkHeight) * (showName ? 0.38 : 0.46), (width - 16) / Math.max(2, valueChars * 0.6)))
  const label = d.label || item.label
  return (
    <div className="keel-dash-stat" data-color-mode={o.colorMode} style={{ ...(background ? { background, color: valueColor } : {}), ...(sparkHeight > 0 ? { paddingBottom: Math.round(sparkHeight * 0.6) } : {}) }}
      data-testid="keel-dash-stat" aria-label={`${label}: ${displayText(shown)}`}>
      {showName && o.textMode !== 'value' ? <Text className="keel-dash-stat-name" fz={nameSize} lineClamp={1}>{label}</Text> : null}
      {o.textMode !== 'name' ? (
        <div className="keel-dash-stat-value keel-dash-num" style={{ fontSize: valueSize, color: valueColor }} data-testid="keel-dash-stat-value">
          {shown.text}
          {shown.suffix ? <span className="keel-dash-stat-unit">{shown.suffix}</span> : null}
        </div>
      ) : null}
      {change !== null ? (
        <div className="keel-dash-delta" data-good={good === null ? undefined : String(good)} data-testid="keel-dash-delta"
          title={t('dashview.previous', { value: previous === null || previous === undefined ? '–' : displayText(formatDisplay(previous, d.config)) })}>
          {change > 0 ? <IconArrowUpRight size={14} aria-hidden /> : change < 0 ? <IconArrowDownRight size={14} aria-hidden /> : <IconMinus size={14} aria-hidden />}
          <span className="keel-dash-num">{percentChangeText(change)}</span>
          <span className="keel-dash-delta-hint">{t('dashview.vsPrevious')}</span>
        </div>
      ) : null}
      {sparkHeight > 0 && item.spark ? (
        <div className="keel-dash-stat-spark">
          <MiniSpark values={item.spark} color={fill ? withAlpha(theme.resolve(fill.text), 0.9) : (shown.color ?? color)} width={Math.max(20, width - 2)} height={sparkHeight}
            label={t('dashview.sparkline', { name: label })} />
        </div>
      ) : null}
    </div>
  )
}

export function StatBody({ widget, ok, width, height }: WidgetRenderProps & { ok: OkResult[] }) {
  const o = optionsOf('stat', widget)
  const theme = useChartTheme()
  const items = valueItems(ok, o.reduce).slice(0, 48)
  const { cols, rows } = tileGrid(items.length, width, height)
  const gap = 8
  const tileW = (width - gap * (cols - 1)) / cols
  const tileH = (height - gap * (rows - 1)) / rows
  const previousOf = (item: ValueItem) => ok.find((r) => r.ref === item.ref)?.frame.previous?.[item.field.name]
  const title = localText(widget.title)
  return (
    <div className="keel-dash-stat-grid" style={{ gridTemplateColumns: `repeat(${cols}, 1fr)`, gap }} data-testid="keel-dash-stat-grid">
      {items.map((item, i) => (
        <StatTile key={item.key} item={item} previous={previousOf(item)} o={o} width={tileW} height={tileH} widget={widget}
          color={theme.series[i % theme.series.length] ?? theme.text} showName={items.length > 1 || !title} />
      ))}
    </div>
  )
}
