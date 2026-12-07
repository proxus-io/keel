import { Text } from '@mantine/core'
import {
  columnOrderingFeature,
  columnPinningFeature,
  columnResizingFeature,
  columnSizingFeature,
  columnVisibilityFeature,
  createColumnHelper,
  rowSortingFeature,
  tableFeatures,
} from '@tanstack/react-table'
import type { DataType, EntityMeta, Row } from '../../api/types'
import { useKeel } from '../../context'
import { formatValue, shortGuid } from '../../format'
import type { ListColumn } from '../../model'
import { SeriesCell } from '../series/LatestValues'
import { FileCell } from './FileCell'
import { MAX_WIDTH, MIN_WIDTH } from './gridLayout'

/**
 * Table features of the list grid: server-side sorting, column visibility, sizing + resizing, ordering and pinning (no client
 * row processing).
 */
export const gridFeatures = tableFeatures({
  rowSortingFeature,
  columnVisibilityFeature,
  columnSizingFeature,
  columnResizingFeature,
  columnOrderingFeature,
  columnPinningFeature,
})
const helper = createColumnHelper<typeof gridFeatures, Row>()

const widths: Record<DataType, number> = {
  string: 220,
  int32: 110,
  int64: 130,
  decimal: 130,
  double: 120,
  boolean: 90,
  guid: 140,
  dateTime: 180,
  date: 130,
  enum: 130,
  json: 220,
}

export const columnWidth = (entity: EntityMeta, column: ListColumn): number => {
  if (column.width !== undefined) return column.width
  if (column.isReferencePath) return 180
  if (column.field === entity.display) return 260
  if (column.dataType === 'string' && column.member.maxLength !== undefined && column.member.maxLength <= 40) return 150
  return widths[column.dataType]
}

export const isRightAligned = (dataType: DataType) =>
  dataType === 'int32' || dataType === 'int64' || dataType === 'decimal' || dataType === 'double'

/**
 * Read-only rendering of a list cell: file members (thumbnail or paperclip, when the row and entity are known), else the cell
 * renderer registered for the column (alias → reference → data type, see KeelRegistry.cellFor), else the formatted value. Latest-value
 * columns of time series render a {@link SeriesCell} (values from the enclosing LatestValuesProvider, not from the row).
 */
export function CellValue(props: { value: unknown; column: ListColumn; row?: Row; entity?: EntityMeta }) {
  const { registry } = useKeel()
  const { value, column, row, entity } = props
  if (column.series) {
    const key = entity?.key
    return <SeriesCell series={column.series} id={key && row ? String(row[key]) : null} />
  }
  if (column.member.file && !column.isReferencePath && row && entity && typeof value === 'string') {
    return <FileCell entity={entity} member={column.member} row={row} value={value} />
  }
  const Cell = registry.cellFor(column)
  if (Cell) return <Cell value={value} column={column} row={row} entity={entity} />
  if (value === null || value === undefined) return null
  if (column.dataType === 'guid') {
    return (
      <Text span ff="monospace" fz="xs" title={String(value)}>
        {shortGuid(String(value))}
      </Text>
    )
  }
  return <>{formatValue(value, column.dataType, column.member, column.isReferencePath ? null : row)}</>
}

export const buildColumnDefs = (columns: readonly ListColumn[], entity?: EntityMeta) =>
  helper.columns(
    columns.map((column) =>
      helper.accessor((row: Row) => row[column.field], {
        id: column.id,
        header: column.caption,
        enableSorting: column.sortable,
        enableHiding: true,
        size: entity ? columnWidth(entity, column) : (column.width ?? widths[column.dataType]),
        minSize: MIN_WIDTH,
        maxSize: MAX_WIDTH,
        cell: (ctx) => <CellValue value={ctx.getValue()} column={column} row={ctx.row.original} entity={entity} />,
      }),
    ),
  )
