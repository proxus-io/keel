import { Badge, Button, Group, Loader, Stack, Text, Tooltip } from '@mantine/core'
import { useEffect, useRef, useState, type DragEvent, type ReactNode } from 'react'
import { useInfiniteRows } from '../../api/hooks'
import type { Criteria, EntityMeta, Row, SortSpec } from '../../api/types'
import { t } from '../../i18n/i18n'
import { columnRequest, withPendingMoves, wipState, type Board, type KanbanColumn } from './kanbanModel'

export type DropState = 'idle' | 'source' | 'allowed' | 'refused'

export interface KanbanColumnViewProps {
  entity: EntityMeta
  board: Board
  column: KanbanColumn
  filter: Criteria | null
  sort: readonly SortSpec[]
  pageSize: number
  count: number | undefined
  pending: ReadonlyMap<string, { to: string; row: Row }>
  keyOf: (row: Row) => string
  /** While a card is dragged: whether it may be dropped here. */
  drop: DropState
  onDrop: () => void
  renderCard: (row: Row) => ReactNode
}

/**
 * One column: header (caption, state color, count against the WIP limit) and its own keyset-paged cards (more load when the end scrolls
 * into view). It accepts a dragged card only when the move is allowed; a refused column shows it while the card hovers.
 */
export function KanbanColumnView(p: KanbanColumnViewProps) {
  const request = columnRequest(p.entity, p.board, p.column, p.filter, p.sort, p.pageSize)
  const rows = useInfiniteRows(p.entity, request)
  const loaded = (rows.data?.pages ?? []).flatMap((page) => page.rows)
  const cards = withPendingMoves(loaded, p.column, p.pending, p.keyOf)
  const [over, setOver] = useState(false)
  const wip = wipState(p.column, p.count)
  const sentinel = useRef<HTMLDivElement>(null)
  const { hasNextPage, isFetchingNextPage, fetchNextPage } = rows

  // Loads the next page when the end of the column scrolls into view (each column pages on its own).
  useEffect(() => {
    const el = sentinel.current
    if (!el || !hasNextPage || typeof IntersectionObserver === 'undefined') return
    const observer = new IntersectionObserver((entries) => {
      if (entries.some((e) => e.isIntersecting) && !isFetchingNextPage) void fetchNextPage()
    })
    observer.observe(el)
    return () => observer.disconnect()
  }, [hasNextPage, isFetchingNextPage, fetchNextPage])

  const dragOver = (e: DragEvent<HTMLElement>) => {
    if (p.drop !== 'allowed') return
    e.preventDefault()
    e.dataTransfer.dropEffect = 'move'
    if (!over) setOver(true)
  }
  const dropHere = (e: DragEvent<HTMLElement>) => {
    e.preventDefault()
    setOver(false)
    if (p.drop === 'allowed') p.onDrop()
  }

  const countText =
    p.count === undefined ? '' : p.column.wipLimit !== undefined ? t('kanban.countOfLimit', { count: p.count, limit: p.column.wipLimit }) : String(p.count)
  const countBadge = (
    <Badge
      size="sm"
      variant={wip === 'over' ? 'filled' : 'light'}
      color={wip === 'over' ? 'red' : wip === 'full' ? 'yellow' : 'gray'}
      radius="sm"
      className="keel-kanban-count"
      data-testid="keel-kanban-count"
      data-wip={wip}
    >
      {countText}
    </Badge>
  )

  return (
    <section
      className="keel-kanban-column"
      data-testid="keel-kanban-column"
      data-column={p.column.name}
      data-drop={p.drop === 'idle' ? undefined : over && p.drop === 'allowed' ? 'over' : p.drop}
      data-wip={wip}
      aria-label={p.column.caption}
      onDragOver={dragOver}
      onDragEnter={dragOver}
      onDragLeave={() => setOver(false)}
      onDrop={dropHere}
    >
      <Group className="keel-kanban-column-header" justify="space-between" wrap="nowrap" gap="xs">
        <Group gap={6} wrap="nowrap">
          <span className="keel-kanban-dot" style={{ background: `var(--mantine-color-${p.column.color ?? 'gray'}-filled)` }} aria-hidden />
          <Text fz="sm" fw={600} className="keel-kanban-column-title">
            {p.column.caption}
          </Text>
        </Group>
        {p.count === undefined ? null : wip === 'over' ? (
          <Tooltip label={t('kanban.overLimit', { limit: p.column.wipLimit ?? 0 })}>{countBadge}</Tooltip>
        ) : (
          countBadge
        )}
      </Group>
      <Stack gap={6} className="keel-kanban-column-body" role="list" aria-label={p.column.caption}>
        {rows.isLoading ? <Loader size="xs" mx="auto" my="sm" aria-label={t('common.loading')} /> : null}
        {rows.error && !rows.isFetchNextPageError ? (
          <Stack gap={4} align="center" py="sm" role="alert">
            <Text fz="xs" c="red">
              {t('kanban.loadFailed')}
            </Text>
            <Button size="compact-xs" variant="light" onClick={() => void rows.refetch()}>
              {t('kanban.retry')}
            </Button>
          </Stack>
        ) : null}
        {cards.map((row) => p.renderCard(row))}
        {!rows.isLoading && !rows.error && cards.length === 0 ? (
          <Text fz="xs" c="dimmed" ta="center" py="sm" className="keel-kanban-empty">
            {t('kanban.empty')}
          </Text>
        ) : null}
        {hasNextPage ? (
          <div ref={sentinel}>
            <Button
              size="compact-xs"
              variant="subtle"
              fullWidth
              loading={isFetchingNextPage}
              onClick={() => void fetchNextPage()}
              data-testid="keel-kanban-more"
            >
              {rows.isFetchNextPageError ? t('kanban.retry') : t('kanban.loadMore')}
            </Button>
          </div>
        ) : null}
      </Stack>
    </section>
  )
}
