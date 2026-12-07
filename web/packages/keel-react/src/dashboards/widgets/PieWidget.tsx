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

export const pieOption = (slices: Slice[], o: PieOptions, theme: ChartTheme, format: (v: number) => string, size: { width: number; height: number }): EChartsCoreOption => {
  const total = slices.reduce((s, x) => s + x.value, 0)
  const right = o.legend === 'right' && size.width > 360
  const bottom = o.legend === 'bottom' || (o.legend === 'right' && !right)
  const center = right ? ['32%', '50%'] : bottom ? ['50%', '44%'] : ['50%', '50%']
  const radiusBase = Math.min(right ? size.width * 0.3 : size.width * 0.45, (bottom ? size.height * 0.72 : size.height * 0.9) / 2)
  const percent = new Intl.NumberFormat(currentFormatLocale(), { style: 'percent', maximumFractionDigits: 1 })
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
      ...(right ? { right: 8, top: 'middle' } : { bottom: 0 }),
      textStyle: { color: theme.text, fontSize: theme.fontSize },
      pageTextStyle: { color: theme.dimmed },
      icon: 'circle', itemWidth: 9, itemHeight: 9,
    },
    graphic: o.donut ? [{
      type: 'text', left: center[0], top: center[1],
      style: { text: format(total), fill: theme.text, fontSize: Math.max(12, radiusBase * 0.22), fontWeight: 700, align: 'center', verticalAlign: 'middle', fontFamily: theme.fontFamily },
    }] : undefined,
    series: [{
      type: 'pie',
      center,
      radius: o.donut ? [radiusBase * 0.6, radiusBase] : [0, radiusBase],
      avoidLabelOverlap: true,
      itemStyle: { borderColor: theme.surface, borderWidth: 2, borderRadius: o.donut ? 4 : 0 },
      label: o.labels === 'none' ? { show: false } : {
        show: true, color: theme.text, fontSize: theme.fontSize,
        formatter: (p: { name: string; value: number; percent: number }) =>
          o.labels === 'percent' ? percent.format(p.percent / 100) : o.labels === 'value' ? format(p.value) : p.name,
        ...(o.donut ? { position: 'outside' } : {}),
      },
      labelLine: { show: o.labels !== 'none', lineStyle: { color: theme.border } },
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
  const data = topCategories(categoryData(ok, t('common.empty')), o.top, t('dashview.others'))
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
