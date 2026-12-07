// Table: rows of a frame (virtualized beyond a few hundred rows), cells formatted and colored by the field config (thresholds /
// mappings as text or background); time-series frames become one row per series with a sparkline and last / min / max / mean.
// A row click follows the widget link, opens the object's detail view (id fields), or cross-filters.

import { Table } from '@mantine/core'
import { useVirtualizer } from '@tanstack/react-virtual'
import { useRef, type CSSProperties, type ReactNode } from 'react'
import { t } from '../../i18n/i18n'
import { paths } from '../../shell/paths'
import { useChartTheme } from '../charts/chartTheme'
import { MiniSpark } from '../charts/MiniSpark'
import { fieldLabel, frameLength, reduceValues, timeFieldOf, timeSeriesOf, type FrameValue, type OkResult } from '../data/frames'
import { themeColor, themeLightColor } from '../format/colors'
import { formatDisplay } from '../format/display'
import { fieldKeyOf, resolveFieldConfig } from '../format/fieldConfig'
import type { FrameField } from '../model/wire'
import type { WidgetRenderProps } from '../registry'
import { useWidgetClick } from './interactions'
import { useDashNavigate } from './links'
import { seriesDisplay } from './seriesFormat'
import { optionsOf, type TableOptions } from './widgetOptions'

const ROW_HEIGHT = 30

interface Column {
  key: string
  label: string
  numeric: boolean
  cell: (row: number) => { node: ReactNode; style?: CSSProperties; sort?: number | string }
}

function VirtualTable({ columns, rows, height, showHeader, onRow }: {
  columns: Column[]
  rows: number
  height: number
  showHeader: boolean
  onRow?: (row: number) => void
}) {
  'use no memo' // the virtualizer is a stable object read on every render (see GridTable)
  const scroll = useRef<HTMLDivElement>(null)
  const virtualizer = useVirtualizer({ count: rows, getScrollElement: () => scroll.current, estimateSize: () => ROW_HEIGHT, overscan: 12, initialRect: { width: 600, height } })
  const items = virtualizer.getVirtualItems()
  const virtual = rows > 150
  const visible = virtual ? items.map((i) => i.index) : Array.from({ length: rows }, (_, i) => i)
  const top = virtual ? (items[0]?.start ?? 0) : 0
  const bottom = virtual ? virtualizer.getTotalSize() - (items[items.length - 1]?.end ?? 0) : 0
  return (
    <div ref={scroll} className="keel-dash-table-scroll" style={{ maxHeight: height }}>
      <Table fz="sm" verticalSpacing={4} horizontalSpacing="sm" highlightOnHover stickyHeader className="keel-dash-table" data-testid="keel-dash-table">
        {showHeader ? (
          <Table.Thead>
            <Table.Tr>{columns.map((c) => <Table.Th key={c.key} ta={c.numeric ? 'right' : undefined}>{c.label}</Table.Th>)}</Table.Tr>
          </Table.Thead>
        ) : null}
        <Table.Tbody>
          {top > 0 ? <tr style={{ height: top }} aria-hidden /> : null}
          {visible.map((r) => (
            <Table.Tr key={r} onClick={onRow ? () => onRow(r) : undefined} data-clickable={onRow ? true : undefined} data-testid="keel-dash-table-row"
              tabIndex={onRow ? 0 : undefined} onKeyDown={onRow ? (e) => (e.key === 'Enter' ? onRow(r) : undefined) : undefined}>
              {columns.map((c) => {
                const cell = c.cell(r)
                return <Table.Td key={c.key} ta={c.numeric ? 'right' : undefined} className={c.numeric ? 'keel-dash-num' : undefined} style={cell.style}>{cell.node}</Table.Td>
              })}
            </Table.Tr>
          ))}
          {bottom > 0 ? <tr style={{ height: bottom }} aria-hidden /> : null}
        </Table.Tbody>
      </Table>
    </div>
  )
}

const cellStyle = (coloring: TableOptions['cellColoring'], token: string | undefined): CSSProperties | undefined => {
  if (!token || coloring === 'none') return undefined
  return coloring === 'background' ? { background: themeLightColor(token), color: themeColor(token), fontWeight: 600 } : { color: themeColor(token), fontWeight: 600 }
}

export function TableBody(props: WidgetRenderProps & { ok: OkResult[] }) {
  const { widget, ok, height, width } = props
  const o = optionsOf('table', widget)
  const theme = useChartTheme()
  const navigate = useDashNavigate()
  const click = useWidgetClick(props)
  const result = ok[0]!
  const frame = result.frame

  if (timeFieldOf(frame)) {
    // One row per series: name, sparkline, last / min / max / mean.
    const series = timeSeriesOf(ok)
    const displays = series.map((s, i) => seriesDisplay(widget, s.ref, s.field, i, theme))
    const calcs = ['last', 'min', 'max', 'mean'] as const
    const columns: Column[] = [
      { key: 'name', label: t('dashview.legend.series'), numeric: false, cell: (r) => ({ node: <span className="keel-dash-legend-item"><span className="keel-dash-swatch" style={{ background: displays[r]!.color }} />{displays[r]!.label}</span> }) },
      ...(o.sparkline && width > 360 ? [{ key: 'spark', label: '', numeric: false, cell: (r: number) => ({ node: <MiniSpark values={series[r]!.values} color={displays[r]!.color} width={96} height={20} label={t('dashview.sparkline', { name: displays[r]!.label })} /> }) }] : []),
      ...calcs.map((c): Column => ({
        key: c, label: t(`dashview.calc.${c}`), numeric: true,
        cell: (r) => {
          const shown = formatDisplay(reduceValues(series[r]!.values, c), displays[r]!.config)
          return { node: <>{shown.text}{shown.suffix ? <small> {shown.suffix}</small> : null}</>, style: cellStyle(o.cellColoring, shown.token) }
        },
      })),
    ]
    return <VirtualTable columns={columns} rows={series.length} height={height} showHeader={o.showHeader} />
  }

  const fields = (o.columns.length ? o.columns.map((c) => frame.fields.find((f) => f.name === c)).filter((f): f is FrameField => !!f) : frame.fields)
    .filter((f) => f.type !== 'id' || o.columns.includes(f.name))
  const idField = frame.fields.find((f) => f.type === 'id' && f.entity)
  const configs = new Map(fields.map((f) => [f.name, resolveFieldConfig(widget.fieldConfig, fieldKeyOf(result.ref, f), f)]))
  const rows = frameLength(frame)
  const columns: Column[] = fields.map((f) => ({
    key: f.name,
    label: configs.get(f.name)?.displayName ? String(configs.get(f.name)!.displayName) : fieldLabel(f),
    numeric: f.type === 'number',
    cell: (r) => {
      const value = (f.values[r] ?? null) as FrameValue
      if (f.type === 'string' && !configs.get(f.name)?.mappings) return { node: value === null ? '' : String(value) }
      const shown = formatDisplay(value, configs.get(f.name) ?? {}, { fieldType: f.type })
      return { node: <>{shown.text}{shown.suffix ? <small> {shown.suffix}</small> : null}</>, style: cellStyle(o.cellColoring, shown.token) }
    },
  }))
  const onRow = props.editing
    ? undefined
    : widget.links?.length && click
      ? (r: number) => click({ value: (fields[0]?.values[r] ?? null) as FrameValue, id: (idField?.values[r] ?? null) as FrameValue, field: idField ?? fields[0] })
      : idField?.entity
        ? (r: number) => {
            const id = idField.values[r]
            if (id !== null && id !== undefined) navigate({ kind: 'route', to: paths.detail(idField.entity!, String(id)) })
          }
        : click
          ? (r: number) => {
              const f = fields.find((x) => x.type === 'string' && x.member)
              if (f) click({ value: (f.values[r] ?? null) as FrameValue, field: f })
            }
          : undefined
  return <VirtualTable columns={columns} rows={rows} height={height} showHeader={o.showHeader} onRow={onRow} />
}
