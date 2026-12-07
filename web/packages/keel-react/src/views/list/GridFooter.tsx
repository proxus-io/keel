import { Loader, Table, Text } from '@mantine/core'
import { aggregateKey, type AggregateFn, type GroupResult } from '../../api/types'
import { formatNumber, formatValue } from '../../format'
import { t } from '../../i18n/i18n'
import type { ListColumn } from '../../model'
import { aggregateLabel } from './ColumnMenu'
import { isRightAligned } from './columns'
import { stickyStyle, type PinSide } from './gridLayout'

/** Footer totals of a list: one server query over the whole filtered set (`groups` without groupBy). */
export interface GridTotals {
  /** Footer total per column id. */
  fns: Record<string, AggregateFn>
  result: GroupResult | undefined
  loading: boolean
  error: unknown
}

export interface GridFooterProps {
  /** Visible columns in display order with their sticky position. */
  columns: readonly { column: ListColumn; pinned?: { side: PinSide; offset: number; edge: boolean } }[]
  totals: GridTotals
  /** Leading selection column (its width, sticky when columns are frozen at the start). */
  lead?: { width: number; sticky: boolean }
}

/** Formats one total: counts as integers, averages as decimals, sum / min / max in the column's own format. */
export const formatTotal = (value: number | string | null | undefined, fn: AggregateFn, column: ListColumn): string => {
  if (value === null || value === undefined) return '–'
  if (fn === 'count') return formatNumber(Number(value), 'int64')
  if (fn === 'avg') return formatNumber(Number(value), column.dataType === 'decimal' ? 'decimal' : 'double')
  return formatValue(value, column.dataType, column.member)
}

/** The sticky totals row (`<tfoot>`) of the grid. */
export function GridFooter({ columns, totals, lead }: GridFooterProps) {
  const failed = !!totals.error
  return (
    <Table.Tfoot className="keel-grid-footer" data-testid="keel-grid-footer">
      <Table.Tr aria-label={t('grid.totalsRow')}>
        {lead ? (
          <Table.Td
            className={lead.sticky ? 'keel-footer-cell keel-select-cell keel-pinned' : 'keel-footer-cell keel-select-cell'}
            data-pinned={lead.sticky ? 'start' : undefined}
            style={lead.sticky ? { insetInlineStart: 0 } : undefined}
          />
        ) : null}
        {columns.map(({ column, pinned }) => {
          const fn = totals.fns[column.id]
          const classes = ['keel-footer-cell']
          if (pinned) classes.push('keel-pinned')
          if (pinned?.edge) classes.push('keel-pinned-edge')
          const raw = fn ? totals.result?.aggregates[aggregateKey({ field: column.field, fn })] : undefined
          return (
            <Table.Td
              key={column.id}
              className={classes.join(' ')}
              data-pinned={pinned?.side}
              data-column={column.id}
              data-numeric={isRightAligned(column.dataType) || fn === 'count' || undefined}
              style={stickyStyle(pinned)}
              data-testid={fn ? 'keel-total' : undefined}
              data-fn={fn}
            >
              {fn ? (
                <span className="keel-total" title={failed ? t('grid.totalsError') : undefined}>
                  <Text span fz="inherit" className="keel-total-fn">
                    {aggregateLabel(fn)}
                  </Text>{' '}
                  {totals.loading && !totals.result ? (
                    <Loader size={10} />
                  ) : failed ? (
                    '–'
                  ) : (
                    <span className="keel-total-value">{formatTotal(raw, fn, column)}</span>
                  )}
                </span>
              ) : null}
            </Table.Td>
          )
        })}
      </Table.Tr>
    </Table.Tfoot>
  )
}
