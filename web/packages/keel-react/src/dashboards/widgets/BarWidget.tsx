// Categorical bars (ECharts): vertical / horizontal, several fields as grouped or stacked bars, top-N with "Others", sorting,
// value labels; a click drills down or cross-filters.

import type { EChartsCoreOption } from 'echarts/core'
import { t } from '../../i18n/i18n'
import { EChart } from '../charts/EChart'
import { useChartTheme, type ChartTheme } from '../charts/chartTheme'
import type { OkResult } from '../data/frames'
import { localText } from '../format/fieldConfig'
import { quantityText } from '../format/units'
import type { WidgetRenderProps } from '../registry'
import { categoryData, sortCategories, topCategories, type CategoryData } from './categories'
import { useWidgetClick } from './interactions'
import { seriesDisplay } from './seriesFormat'
import { optionsOf, type BarOptions } from './widgetOptions'

const tooltipBase = (theme: ChartTheme) => ({
  backgroundColor: theme.surface,
  borderColor: theme.border,
  textStyle: { color: theme.text, fontSize: theme.fontSize },
  confine: true,
})

export const barOption = (
  data: CategoryData,
  series: { label: string; color: string; format: (v: number) => string; unit?: string }[],
  o: BarOptions,
  theme: ChartTheme,
): EChartsCoreOption => {
  const horizontal = o.orientation === 'horizontal'
  const unit = series[0]?.unit
  const valueAxis = {
    type: 'value',
    axisLabel: { color: theme.dimmed, fontSize: theme.fontSize, formatter: (v: number) => quantityText(v, { unit, compact: true }) },
    splitLine: { lineStyle: { color: theme.grid } },
  }
  const categoryAxis = {
    type: 'category',
    data: data.categories,
    inverse: horizontal,
    axisLabel: { color: theme.text, fontSize: theme.fontSize, hideOverlap: true, ...(horizontal ? { width: 120, overflow: 'truncate' } : { interval: 'auto', overflow: 'truncate', width: 90 }) },
    axisLine: { lineStyle: { color: theme.border } },
    axisTick: { show: false },
  }
  return {
    animationDuration: 300,
    aria: { enabled: true },
    // Value labels at the end of horizontal bars need room on the right (containLabel only covers the axes).
    grid: { left: 8, right: horizontal && o.showValues ? 56 : 16, top: series.length > 1 ? 28 : 12, bottom: 8, containLabel: true },
    legend: series.length > 1 ? { top: 0, textStyle: { color: theme.text, fontSize: theme.fontSize }, icon: 'roundRect', itemWidth: 10, itemHeight: 10 } : undefined,
    tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' }, ...tooltipBase(theme), valueFormatter: (v: unknown) => (typeof v === 'number' ? (series[0]?.format(v) ?? String(v)) : '–') },
    xAxis: horizontal ? valueAxis : categoryAxis,
    yAxis: horizontal ? categoryAxis : valueAxis,
    series: data.series.map((s, i) => ({
      type: 'bar',
      name: series[i]?.label ?? s.label,
      data: s.values,
      stack: o.stacked ? 'total' : undefined,
      barMaxWidth: 48,
      itemStyle: { color: series[i]?.color, borderRadius: o.stacked ? 0 : horizontal ? [0, 4, 4, 0] : [4, 4, 0, 0] },
      emphasis: { focus: 'series' },
      label: o.showValues
        ? { show: true, position: o.stacked ? 'inside' : horizontal ? 'right' : 'top', color: o.stacked ? '#fff' : theme.text, fontSize: theme.fontSize,
            formatter: (p: { value: unknown }) => (typeof p.value === 'number' ? (series[i]?.format(p.value) ?? '') : '') }
        : undefined,
    })),
  }
}

export function BarBody(props: WidgetRenderProps & { ok: OkResult[] }) {
  const { widget, ok, width, height } = props
  const o = optionsOf('bar', widget)
  const theme = useChartTheme()
  const click = useWidgetClick(props)
  const data = topCategories(sortCategories(categoryData(ok, t('dashview.noValueCategory')), o.sort), o.top, o.others ? t('dashview.others') : null)
  const series = data.series.map((s, i) => {
    const d = seriesDisplay(widget, s.ref, s.field, i, theme)
    return { label: d.label, color: d.color, format: d.format, unit: d.config.unit }
  })
  const label = `${localText(widget.title)}: ${data.categories.slice(0, 10).map((c, i) => `${c} ${data.series[0]?.values[i] ?? ''}`).join(', ')}`
  return (
    <EChart option={barOption(data, series, o, theme)} width={width} height={height} ariaLabel={label}
      onClick={click ? (e) => {
        const key = data.keys[e.dataIndex]
        if (key !== null && key !== undefined) click({ value: key, id: key, field: data.categoryField })
      } : undefined} />
  )
}
