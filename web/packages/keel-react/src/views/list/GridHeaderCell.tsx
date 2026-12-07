import { Group, Table, UnstyledButton } from '@mantine/core'
import { IconArrowDown, IconArrowUp, IconArrowsSort } from '@tabler/icons-react'
import type { Header } from '@tanstack/react-table'
import type { KeyboardEvent } from 'react'
import type { Row } from '../../api/types'
import { t } from '../../i18n/i18n'
import type { ListColumn } from '../../model'
import { ColumnFilterControl } from './ColumnFilterControl'
import { ColumnMenu, type ColumnMenuProps } from './ColumnMenu'
import { isRightAligned, type gridFeatures } from './columns'
import type { ColumnFilter } from './filterModel'
import { MAX_WIDTH, MIN_WIDTH, stickyStyle, type PinSide } from './gridLayout'

/** Drag-and-drop reordering of header cells (HTML5 drag events; the column menu and chooser are the keyboard alternative). */
export interface HeaderDrag {
  dragging: string | null
  over: string | null
  onStart: (id: string) => void
  onOver: (id: string) => void
  onDrop: (id: string) => void
  onEnd: () => void
}

export interface GridHeaderCellProps {
  header: Header<typeof gridFeatures, Row, unknown>
  column: ListColumn
  multiSort: boolean
  filter: ColumnFilter | undefined
  onFilterChange: (filter: ColumnFilter | undefined) => void
  size: number
  pinned?: { side: PinSide; offset: number; edge: boolean }
  /** Column tools (menu, resize keys, drag); absent: a plain sortable header. */
  tools?: Omit<ColumnMenuProps, 'column'> & { onResizeBy: (delta: number) => void; drag: HeaderDrag }
}

const KEY_STEP = 10

/** One column header: sort toggle, filter, column menu, drag-to-reorder and a resize handle on its trailing edge. */
export function GridHeaderCell(p: GridHeaderCellProps) {
  'use no memo' // reads the TanStack header/column (stable objects) on every render
  const { header, column, tools } = p
  const sorted = header.column.getIsSorted()
  const sortIndex = header.column.getSortIndex()
  const resizing = header.column.getIsResizing()
  const resizeHandler = header.getResizeHandler()
  const drag = tools?.drag
  const id = column.id
  const onResizeKey = (e: KeyboardEvent<HTMLDivElement>) => {
    if (!tools) return
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
      e.preventDefault()
      tools.onResizeBy((e.key === 'ArrowRight' ? 1 : -1) * (e.shiftKey ? KEY_STEP * 5 : KEY_STEP))
    } else if (e.key === 'Enter' || e.key === 'Home') {
      e.preventDefault()
      tools.onResetWidth()
    }
  }
  const classes = ['keel-header-cell']
  if (p.pinned) classes.push('keel-pinned')
  if (p.pinned?.edge) classes.push('keel-pinned-edge')
  return (
    <Table.Th
      style={{ width: p.size, ...stickyStyle(p.pinned) }}
      className={classes.join(' ')}
      data-pinned={p.pinned?.side}
      data-column={id}
      data-drop-target={drag && drag.over === id && drag.dragging !== id ? true : undefined}
      aria-sort={sorted === 'asc' ? 'ascending' : sorted === 'desc' ? 'descending' : undefined}
      data-numeric={isRightAligned(column.dataType) || undefined}
      onDragOver={
        drag
          ? (e) => {
              if (!drag.dragging) return
              e.preventDefault()
              e.dataTransfer.dropEffect = 'move'
              if (drag.over !== id) drag.onOver(id)
            }
          : undefined
      }
      onDrop={
        drag
          ? (e) => {
              if (!drag.dragging) return
              e.preventDefault()
              drag.onDrop(id)
            }
          : undefined
      }
    >
      <Group
        gap={2}
        wrap="nowrap"
        justify="space-between"
        className="keel-header-drag"
        draggable={!!drag && !resizing}
        data-dragging={drag?.dragging === id || undefined}
        onDragStart={
          drag
            ? (e) => {
                e.dataTransfer.effectAllowed = 'move'
                e.dataTransfer.setData('text/plain', column.caption)
                drag.onStart(id)
              }
            : undefined
        }
        onDragEnd={drag ? () => drag.onEnd() : undefined}
      >
        {header.column.getCanSort() ? (
          <UnstyledButton className="keel-sort-button" onClick={header.column.getToggleSortingHandler()} title={t('list.sortHint')}>
            <span className="keel-header-text">{column.caption}</span>
            {sorted === 'asc' ? (
              <IconArrowUp size={12} aria-hidden />
            ) : sorted === 'desc' ? (
              <IconArrowDown size={12} aria-hidden />
            ) : (
              <IconArrowsSort size={12} aria-hidden className="keel-sort-idle" />
            )}
            {sorted && p.multiSort ? <span className="keel-sort-index">{sortIndex + 1}</span> : null}
          </UnstyledButton>
        ) : (
          <span className="keel-header-text">{column.caption}</span>
        )}
        <Group gap={0} wrap="nowrap" className="keel-header-tools">
          <ColumnFilterControl column={column} value={p.filter} onChange={p.onFilterChange} />
          {tools ? <ColumnMenu column={column} {...tools} /> : null}
        </Group>
      </Group>
      {tools && header.column.getCanResize() ? (
        <div
          role="separator"
          aria-orientation="vertical"
          aria-label={t('grid.resize', { caption: column.caption })}
          aria-valuenow={p.size}
          aria-valuemin={MIN_WIDTH}
          aria-valuemax={MAX_WIDTH}
          tabIndex={0}
          className="keel-resize-handle"
          data-resizing={resizing || undefined}
          data-testid="keel-resize-handle"
          onMouseDown={resizeHandler}
          onTouchStart={resizeHandler}
          onDoubleClick={() => tools.onResetWidth()}
          onClick={(e) => e.stopPropagation()}
          onKeyDown={onResizeKey}
        />
      ) : null}
    </Table.Th>
  )
}
