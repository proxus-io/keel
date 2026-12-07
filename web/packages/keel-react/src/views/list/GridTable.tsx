import { Badge, Box, Button, Checkbox, Group, Loader, Table, Text, UnstyledButton } from '@mantine/core'
import { IconChevronDown, IconChevronRight } from '@tabler/icons-react'
import type { ReactTable } from '@tanstack/react-table'
import { useVirtualizer } from '@tanstack/react-virtual'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useKeel } from '../../context'
import { toFormValues } from '../../schema/formValues'
import { appearanceFor, appearanceStyle, type AppearanceResult } from '../appearance'
import { errorMessage } from '../../api/client'
import { aggregateKey, type AggregateSpec, type EntityMeta, type Row } from '../../api/types'
import { formatGroupKey, formatNumber, formatValue } from '../../format'
import { memberByName, type ListColumn } from '../../model'
import { isRightAligned, type gridFeatures } from './columns'
import { GridFooter, type GridTotals } from './GridFooter'
import { GridHeaderCell, type GridHeaderCellProps } from './GridHeaderCell'
import {
  allowedAggregates,
  clampWidth,
  dropColumn,
  effectiveTotals,
  emptyLayout,
  pin,
  pinOffsets,
  pinSide,
  stickyStyle,
  type GridLayout,
} from './gridLayout'
import type { ColumnFilter, ColumnFilters } from './filterModel'
import type { GridItem } from './useListData'
import { t } from '../../i18n/i18n'

export const rowHeights = { compact: 28, standard: 34, comfortable: 42 } as const
const SELECT_WIDTH = 36

/** Checkbox selection of rows (targets of server actions). Keys are the rows' key values. */
export interface GridSelection {
  selected: ReadonlySet<string>
  /** Click on a row checkbox; `shift` selects the range from the last clicked row. */
  onToggle: (key: string, shift: boolean) => void
  /** Header checkbox: select all loaded rows / clear. */
  onToggleAll: () => void
  /** Number of loaded rows (header checkbox state). */
  loaded: number
}
export type Density = keyof typeof rowHeights

export interface GridTableProps {
  /** Accessible name of the table (default: the entity caption). */
  label?: string
  entity: EntityMeta
  table: ReactTable<typeof gridFeatures, Row>
  columns: readonly ListColumn[]
  items: GridItem[]
  density: Density
  filters: ColumnFilters
  onFilterChange: (columnId: string, filter: ColumnFilter | undefined) => void
  groupBy: string | null
  groupAggregates: AggregateSpec[]
  onToggleGroup: (key: GridItem & { type: 'group' }) => void
  onLoadMoreGroup: (item: GridItem & { type: 'more' }) => void
  onEndReached: () => void
  hasMore: boolean
  loadingMore: boolean
  /** The last next-page load failed: automatic loading stops until {@link GridTableProps.onRetryNextPage} is used. */
  nextPageError?: unknown
  onRetryNextPage?: () => void
  onRowOpen?: (row: Row) => void
  emptyState?: ReactNode
  selection?: GridSelection
  /**
   * The column layout (widths, order, frozen columns, totals) the table state mirrors. With `onLayoutChange` the headers offer
   * resizing, drag-and-drop reordering and the column menu (pin, move, footer total).
   */
  layout?: GridLayout
  onLayoutChange?: (layout: GridLayout) => void
  /** Footer totals (rendered when at least one column has a total). */
  totals?: GridTotals
}

/** Virtualized, server-side-sorted grid. Only the visible window of rows is in the DOM (spacer rows keep the scroll size). */
export function GridTable(p: GridTableProps) {
  'use no memo' // TanStack Table / Virtual instances are stable objects whose reads must re-run on every render.
  const scrollRef = useRef<HTMLDivElement>(null)
  const height = rowHeights[p.density]
  const virtualizer = useVirtualizer({
    count: p.items.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: () => height,
    getItemKey: (index) => p.items[index]?.key ?? index,
    overscan: 16,
  })
  useEffect(() => {
    virtualizer.measure()
  }, [height, virtualizer])

  const virtualItems = virtualizer.getVirtualItems()
  const last = virtualItems[virtualItems.length - 1]
  // Loads more when the visible window nears the end (flat) or shows a group's "more" row. Runs only when the window, the
  // items or the loading state change, and never for a failed load: a failing page must not be re-requested on every
  // render — the user retries explicitly.
  const firstIndex = virtualItems[0]?.index ?? -1
  const lastIndex = last?.index ?? -1
  const { items, hasMore, loadingMore, nextPageError, onEndReached, onLoadMoreGroup } = p
  useEffect(() => {
    if (lastIndex < 0) return
    if (lastIndex >= items.length - 20 && hasMore && !loadingMore && !nextPageError) onEndReached()
    for (let i = Math.max(firstIndex, 0); i <= lastIndex; i++) {
      const item = items[i]
      if (item?.type === 'more' && !item.loading && !item.error) onLoadMoreGroup(item)
    }
    // The callbacks are recreated by the parent on every render; they are read when the inputs above change.
  }, [firstIndex, lastIndex, items, hasMore, loadingMore, nextPageError])

  const rowModel = p.table.getRowModel().rows
  // Visible leaf columns in display order (layout order, frozen columns at their side) with their model widths.
  const visibleColumns = p.table.getVisibleLeafColumns()
  const columnById = new Map(p.columns.map((c) => [c.id, c]))
  const sizes = new Map(visibleColumns.map((c) => [c.id, c.getSize()]))
  const ids = visibleColumns.map((c) => c.id)
  const layout = p.layout ?? emptyLayout()
  const sel = p.entity.key ? p.selection : undefined
  const keyName = p.entity.key
  const stickySelect = !!sel && ids.some((id) => layout.pinning.start.includes(id))
  const pins = pinOffsets(ids, (id) => sizes.get(id) ?? 0, layout.pinning, sel ? SELECT_WIDTH : 0)
  const totalWidth = ids.reduce((sum, id) => sum + (sizes.get(id) ?? 0), 0) + (sel ? SELECT_WIDTH : 0)
  const [drag, setDrag] = useState<{ dragging: string | null; over: string | null }>({ dragging: null, over: null })
  const update = p.onLayoutChange
  const totalsByColumn = update ? effectiveTotals(p.columns, layout) : {}
  const toolsFor = (id: string, index: number): GridHeaderCellProps['tools'] => {
    if (!update) return undefined
    const side = pinSide(layout, id)
    const neighbor = (delta: -1 | 1) => {
      const other = ids[index + delta]
      return other !== undefined && pinSide(layout, other) === side ? other : undefined
    }
    const column = columnById.get(id)!
    const size = sizes.get(id) ?? 0
    const left = neighbor(-1)
    const right = neighbor(1)
    return {
      pinned: side,
      canMoveLeft: left !== undefined,
      canMoveRight: right !== undefined,
      onPin: (next) => update(pin(layout, id, next)),
      onMove: (delta) => {
        const target = delta < 0 ? left : right
        if (target !== undefined) update(dropColumn(layout, p.columns, id, target))
      },
      total: totalsByColumn[id],
      allowedTotals: allowedAggregates(column),
      onTotal: (fn) => {
        const totals = { ...totalsByColumn }
        if (fn) totals[id] = fn
        else delete totals[id]
        update({ ...layout, totals })
      },
      onResetWidth: () => {
        const sizing = { ...layout.sizing }
        delete sizing[id]
        update({ ...layout, sizing })
      },
      onResizeBy: (delta) => update({ ...layout, sizing: { ...layout.sizing, [id]: clampWidth(size + delta) } }),
      drag: {
        ...drag,
        onStart: (from) => setDrag({ dragging: from, over: null }),
        onOver: (over) => setDrag((d) => ({ ...d, over })),
        onDrop: (target) => {
          const from = drag.dragging
          setDrag({ dragging: null, over: null })
          if (from && from !== target) update(dropColumn(layout, p.columns, from, target))
        },
        onEnd: () => setDrag({ dragging: null, over: null }),
      },
    }
  }
  const pinnedClass = (id: string, base?: string) => {
    const pinned = pins.get(id)
    if (!pinned) return base
    return [base, 'keel-pinned', pinned.edge ? 'keel-pinned-edge' : undefined].filter(Boolean).join(' ')
  }
  const selectSticky = stickySelect ? { className: 'keel-select-cell keel-pinned', 'data-pinned': 'start', style: { insetInlineStart: 0 } } : null
  const paddingTop = virtualItems[0]?.start ?? 0
  const paddingBottom = last ? virtualizer.getTotalSize() - last.end : 0
  const colSpan = Math.max(1, ids.length) + (sel ? 1 : 0)
  const selectedLoaded = sel ? sel.selected.size : 0
  const groupColumn = p.groupBy ? p.columns.find((c) => c.field === p.groupBy) : undefined
  const groupMember = p.groupBy ? (groupColumn?.member ?? memberByName(p.entity, p.groupBy)) : undefined
  // Conditional Appearance per row (UI only), memoized per loaded row object; reset when the rules change.
  const { user } = useKeel()
  const rules = p.entity.appearance
  const appearanceCache = useRef<{ rules: unknown; map: WeakMap<Row, AppearanceResult> }>({ rules, map: new WeakMap() })
  if (appearanceCache.current.rules !== rules) appearanceCache.current = { rules, map: new WeakMap() }
  const appearanceOf = (row: Row): AppearanceResult | undefined => {
    if (!rules || rules.length === 0) return undefined
    const cache = appearanceCache.current.map
    let result = cache.get(row)
    if (!result) {
      result = appearanceFor(p.entity, 'list', toFormValues(p.entity.members, row), { userId: user?.id, tenantId: user?.tenantId, now: new Date() })
      cache.set(row, result)
    }
    return result
  }

  return (
    <Box ref={scrollRef} className="keel-grid-scroll" data-density={p.density} data-testid="keel-grid">
      <Table
        stickyHeader
        highlightOnHover
        withRowBorders
        verticalSpacing={0}
        className="keel-grid"
        style={{ width: Math.max(totalWidth, 0), minWidth: '100%', tableLayout: 'fixed' }}
        aria-rowcount={p.items.length}
        aria-label={p.label ?? p.entity.caption}
      >
        <Table.Thead>
          {p.table.getHeaderGroups().map((group) => (
            <Table.Tr key={group.id}>
              {sel ? (
                <Table.Th
                  style={{ width: SELECT_WIDTH, ...selectSticky?.style }}
                  className={selectSticky?.className ?? 'keel-select-cell'}
                  data-pinned={selectSticky?.['data-pinned']}
                >
                  <Checkbox
                    size="xs"
                    aria-label={t('list.selectAll')}
                    checked={sel.loaded > 0 && selectedLoaded >= sel.loaded}
                    indeterminate={selectedLoaded > 0 && selectedLoaded < sel.loaded}
                    onChange={() => sel.onToggleAll()}
                    data-testid="keel-select-all"
                  />
                </Table.Th>
              ) : null}
              {group.headers.map((header, index) => {
                const column = columnById.get(header.column.id)!
                return (
                  <GridHeaderCell
                    key={header.id}
                    header={header}
                    column={column}
                    multiSort={p.table.state.sorting.length > 1}
                    filter={p.filters[column.id]}
                    onFilterChange={(f) => p.onFilterChange(column.id, f)}
                    size={sizes.get(column.id) ?? header.getSize()}
                    pinned={pins.get(column.id)}
                    tools={toolsFor(column.id, index)}
                  />
                )
              })}
            </Table.Tr>
          ))}
        </Table.Thead>
        <Table.Tbody>
          {paddingTop > 0 ? (
            <tr aria-hidden>
              <td colSpan={colSpan} style={{ height: paddingTop, padding: 0, border: 0 }} />
            </tr>
          ) : null}
          {virtualItems.map((v) => {
            const item = p.items[v.index]
            if (!item) return null
            if (item.type === 'group') {
              const label = formatGroupKey(item.group.key, groupColumn?.dataType ?? groupMember?.dataType ?? 'string', groupMember)
              return (
                <Table.Tr key={item.key} className="keel-group-row" style={{ height }}>
                  <Table.Td colSpan={colSpan}>
                    <UnstyledButton
                      className="keel-group-button"
                      aria-expanded={item.expanded}
                      onClick={() => p.onToggleGroup(item)}
                      data-testid="keel-group-row"
                    >
                      {item.expanded ? <IconChevronDown size={14} aria-hidden /> : <IconChevronRight size={14} aria-hidden />}
                      <Text span fw={600} fz="sm">
                        {groupColumn?.caption ?? groupMember?.caption ?? p.groupBy}: {label}
                      </Text>
                      <Badge size="sm" variant="light" radius="sm">
                        {formatNumber(item.group.count, 'int64')}
                      </Badge>
                      {p.groupAggregates.map((a) => {
                        const value = item.group.aggregates[aggregateKey(a)]
                        const member = memberByName(p.entity, a.field)
                        return (
                          <Text span fz="xs" className="keel-group-aggregate" key={aggregateKey(a)}>
                            Σ {member?.caption ?? a.field}: {value === null || value === undefined ? '–' : formatValue(value, member?.dataType ?? 'double', member)}
                          </Text>
                        )
                      })}
                    </UnstyledButton>
                  </Table.Td>
                </Table.Tr>
              )
            }
            if (item.type === 'more') {
              return (
                <Table.Tr key={item.key} style={{ height }} data-testid="keel-group-more">
                  <Table.Td colSpan={colSpan} className="keel-more-cell">
                    {item.error ? (
                      <Group gap={6} role="alert" wrap="nowrap">
                        <Text fz="xs" c="red">
                          {t('list.rowsError', { message: errorMessage(item.error) })}
                        </Text>
                        <Button size="compact-xs" variant="default" onClick={() => p.onLoadMoreGroup(item)}>
                          {t('common.retry')}
                        </Button>
                      </Group>
                    ) : (
                      <Group gap={6}>
                        <Loader size="xs" />
                        <Text fz="xs">{t('list.loadingRows')}</Text>
                      </Group>
                    )}
                  </Table.Td>
                </Table.Tr>
              )
            }
            const row = rowModel[item.index]
            if (!row) return null
            const open = p.onRowOpen
            const rowKey = keyName ? String(item.row[keyName]) : ''
            const checked = !!sel && sel.selected.has(rowKey)
            const look = appearanceOf(item.row)
            const rowStyle = look ? appearanceStyle(look.row) : undefined
            return (
              <Table.Tr
                key={item.key}
                style={{ height, ...rowStyle }}
                data-appearance={rowStyle ? 'styled' : undefined}
                className={open ? 'keel-row keel-row-link' : 'keel-row'}
                data-selected={checked || undefined}
                aria-selected={sel ? checked : undefined}
                tabIndex={open ? 0 : undefined}
                aria-rowindex={v.index + 2}
                onClick={open ? () => open(item.row) : undefined}
                onKeyDown={open ? (e) => e.key === 'Enter' && open(item.row) : undefined}
                data-testid="keel-row"
              >
                {sel ? (
                  <Table.Td
                    className={selectSticky?.className ?? 'keel-select-cell'}
                    data-pinned={selectSticky?.['data-pinned']}
                    style={selectSticky?.style}
                    onClick={(e) => e.stopPropagation()}
                  >
                    <Checkbox
                      size="xs"
                      aria-label={t('list.selectRow')}
                      checked={checked}
                      onChange={() => undefined}
                      onClick={(e) => sel.onToggle(rowKey, e.shiftKey)}
                      onKeyDown={(e) => e.stopPropagation()}
                      data-testid="keel-row-select"
                    />
                  </Table.Td>
                ) : null}
                {row.getVisibleCells().map((cell) => {
                  const column = columnById.get(cell.column.id)!
                  const effect = look?.items[column.member.name]
                  const hidden = effect?.visible === false || (look?.row.visible === false && effect?.visible !== true)
                  const cellStyle = effect ? appearanceStyle(effect) : undefined
                  const pinned = pins.get(column.id)
                  return (
                    <Table.Td key={cell.id} data-numeric={isRightAligned(column.dataType) || undefined} data-column={column.id}
                      className={pinnedClass(column.id)} data-pinned={pinned?.side}
                      style={pinned ? { ...cellStyle, ...stickyStyle(pinned) } : cellStyle} data-appearance={cellStyle ? 'styled' : undefined}>
                      {hidden ? null : <p.table.FlexRender cell={cell} />}
                    </Table.Td>
                  )
                })}
              </Table.Tr>
            )
          })}
          {paddingBottom > 0 ? (
            <tr aria-hidden>
              <td colSpan={colSpan} style={{ height: paddingBottom, padding: 0, border: 0 }} />
            </tr>
          ) : null}
          {p.items.length === 0 && p.emptyState ? (
            <Table.Tr>
              <Table.Td colSpan={colSpan}>{p.emptyState}</Table.Td>
            </Table.Tr>
          ) : null}
        </Table.Tbody>
        {p.totals && Object.keys(p.totals.fns).length > 0 ? (
          <GridFooter
            columns={ids.map((id) => ({ column: columnById.get(id)!, pinned: pins.get(id) }))}
            totals={p.totals}
            lead={sel ? { width: SELECT_WIDTH, sticky: stickySelect } : undefined}
          />
        ) : null}
      </Table>
      {p.nextPageError && !p.loadingMore ? (
        <Group className="keel-grid-loading" gap={6} role="alert" data-testid="keel-next-page-error">
          <Text fz="xs" c="red">
            {t('list.moreRowsError', { message: errorMessage(p.nextPageError) })}
          </Text>
          {p.onRetryNextPage ? (
            <Button size="compact-xs" variant="default" onClick={p.onRetryNextPage}>
              {t('common.retry')}
            </Button>
          ) : null}
        </Group>
      ) : null}
      {p.loadingMore ? (
        <Group className="keel-grid-loading" gap={6} role="status">
          <Loader size="xs" />
          <Text fz="xs">{t('list.loadingMore')}</Text>
        </Group>
      ) : null}
    </Box>
  )
}
