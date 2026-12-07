// Pie / donut (ECharts): the first numeric field per category, top-N with "Others", the total in the donut's middle, legend
// right / bottom; a click drills down or cross-filters.

import type { EChartsCoreOption } from 'echarts/core'
import { currentFormatLocale, t } from '../../i18n/i18n'
import { EChart } from '../charts/EChart'
import { useChartTheme, type ChartTheme } from '../charts/chartTheme'
import type { OkResult } from '../data/frames'
import { localText } from '../format/fieldConfig'
import type { WidgetRenderProps } from '../registry'
import { categoryData, topCategories } from './categories'
import { useWidgetClick } from './interactions'
import { seriesDisplay } from './seriesFormat'
import { optionsOf, type PieOptions } from './widgetOptions'

export interface Slice {
  name: string
  value: number
  color: string
}

/** Shortens a legend name to `max` characters (the tooltip keeps the full name). */
const clip = (s: string, max: number) => (s.length > max ? `${s.slice(0, Math.max(1, max - 1))}…` : s)
const plain = (s: string) => s.replace(/[{}|]/g, '')

/** Outer labels crowd when there are many or thin slices or the pie is small; the legend (with percentages) carries them then. */
export const pieLabelsCrowded = (slices: readonly Slice[], radius: number): boolean => {
  const total = slices.reduce((s, x) => s + x.value, 0) || 1
  const thin = slices.filter((s) => s.value / total < 0.04).length
  return slices.length > 6 || thin > 1 || radius < 64
}

export const pieOption = (slices: Slice[], o: PieOptions, theme: ChartTheme, format: (v: number) => string, size: { width: number; height: number }): EChartsCoreOption => {
  const total = slices.reduce((s, x) => s + x.value, 0)
  const right = o.legend === 'right' && size.width > 360
  const bottom = o.legend === 'bottom' || (o.legend === 'right' && !right)
  const legendRows = bottom ? Math.min(3, Math.ceil(slices.length / Math.max(1, Math.floor(size.width / 150)))) : 0
  const bottomSpace = bottom ? legendRows * (theme.fontSize + 10) + 8 : 0
  const center = right ? ['30%', '50%'] : bottom ? ['50%', `${((size.height - bottomSpace) / 2 / Math.max(1, size.height)) * 100}%`] : ['50%', '50%']
  const radiusBase = Math.max(16, Math.min(right ? size.width * 0.27 : size.width * 0.4, ((size.height - bottomSpace) * 0.86) / 2))
  const percent = new Intl.NumberFormat(currentFormatLocale(), { style: 'percent', maximumFractionDigits: 1 })
  const share = (v: number) => percent.format(total > 0 ? v / total : 0)
  const byName = new Map(slices.map((s) => [s.name, s]))
  // The legend carries the percentages (or values); outer labels only without a legend, or for names when there is room.
  const showLabels = o.labels !== 'none' && (o.legend === 'hidden' || (o.labels === 'name' && !pieLabelsCrowded(slices, radiusBase)))
  const nameChars = Math.max(6, Math.floor((right ? size.width * 0.4 - 70 : 130) / (theme.fontSize * 0.58)))
  return {
    animationDuration: 300,
    aria: { enabled: true },
    tooltip: {
      trigger: 'item', confine: true, backgroundColor: theme.surface, borderColor: theme.border, textStyle: { color: theme.text, fontSize: theme.fontSize },
      formatter: (p: { name: string; value: number; percent: number }) => {
        const esc = (s: string) => s.replace(/[&<>"]/g, (c) => `&#${c.charCodeAt(0)};`)
        return `${esc(p.name)}<br/><b>${esc(format(p.value))}</b> (${esc(percent.format(p.percent / 100))})`
      },
    },
    legend: o.legend === 'hidden' ? undefined : {
      type: 'scroll',
      orient: right ? 'vertical' : 'horizontal',
      ...(right ? { right: 4, top: 'middle', itemGap: 8 } : { bottom: 0, left: 'center' }),
      formatter: (name: string) => {
        const s = byName.get(name)
        const extra = !s || o.labels === 'none' ? '' : o.labels === 'value' ? format(s.value) : share(s.value)
        return `{n|${plain(clip(name, nameChars))}}${extra ? `{p|${plain(extra)}}` : ''}`
      },
      tooltip: { show: true },
      textStyle: {
        color: theme.text, fontSize: theme.fontSize,
        rich: {
          n: { color: theme.text, fontSize: theme.fontSize, width: right ? nameChars * theme.fontSize * 0.58 : undefined, padding: [0, 6, 0, 0] },
          p: { color: theme.dimmed, fontSize: theme.fontSize, fontFamily: theme.fontFamily, align: 'right' },
        },
      },
      pageTextStyle: { color: theme.dimmed },
      pageIconColor: theme.dimmed,
      pageIconInactiveColor: theme.grid,
      icon: 'circle', itemWidth: 8, itemHeight: 8,
    },
    graphic: o.donut ? [{
      type: 'text', left: center[0], top: center[1],
      style: { text: format(total), fill: theme.text, fontSize: Math.max(12, radiusBase * 0.24), fontWeight: 700, align: 'center', verticalAlign: 'middle', fontFamily: theme.fontFamily },
    }] : undefined,
    series: [{
      type: 'pie',
      center,
      radius: o.donut ? [radiusBase * 0.62, radiusBase] : [0, radiusBase],
      avoidLabelOverlap: true,
      itemStyle: { borderColor: theme.surface, borderWidth: 2, borderRadius: o.donut ? 4 : 0 },
      label: !showLabels ? { show: false } : {
        show: true, color: theme.dimmed, fontSize: theme.fontSize, overflow: 'none',
        formatter: (p: { name: string; value: number; percent: number }) =>
          p.percent < 3 ? '' : o.labels === 'percent' ? percent.format(p.percent / 100) : o.labels === 'value' ? format(p.value) : p.name,
        ...(o.donut ? { position: 'outside' } : {}),
      },
      labelLine: { show: showLabels, length: 6, length2: 8, lineStyle: { color: theme.border } },
      emphasis: { scaleSize: 4 },
      data: slices.map((s) => ({ name: s.name, value: s.value, itemStyle: { color: s.color } })),
    }],
  }
}

export function PieBody(props: WidgetRenderProps & { ok: OkResult[] }) {
  const { widget, ok, width, height } = props
  const o = optionsOf('pie', widget)
  const theme = useChartTheme()
  const click = useWidgetClick(props)
  const data = topCategories(categoryData(ok, t('dashview.noValueCategory')), o.top, t('dashview.others'))
  const first = data.series[0]
  const display = first ? seriesDisplay(widget, first.ref, first.field, 0, theme) : null
  const slices: Slice[] = data.categories.map((name, i) => ({
    name,
    value: first?.values[i] ?? 0,
    color: data.keys[i] === null && i === data.categories.length - 1 && o.top > 0 ? theme.other : (theme.series[i % theme.series.length] ?? theme.text),
  }))
  const format = display?.format ?? ((v: number) => String(v))
  const label = `${localText(widget.title)}: ${slices.slice(0, 10).map((s) => `${s.name} ${format(s.value)}`).join(', ')}`
  return (
    <EChart option={pieOption(slices, o, theme, format, { width, height })} width={width} height={height} ariaLabel={label}
      onClick={click ? (e) => {
        const key = data.keys[e.dataIndex]
        if (key !== null && key !== undefined) click({ value: key, id: key, field: data.categoryField })
      } : undefined} />
  )
}
