import { Button, Group, Modal, Stack, Text, Textarea } from '@mantine/core'
import { useState } from 'react'
import { MAX_REASON_LENGTH } from '../../actions/actions'
import { useGroups } from '../../api/hooks'
import type { Criteria, EntityMeta, Row, SortSpec } from '../../api/types'
import { t } from '../../i18n/i18n'
import { KanbanCard } from './KanbanCard'
import { KanbanColumnView, type DropState } from './KanbanColumnView'
import { boardMovable, canMove, cardColumns, columnCounts, columnOf, countsRequest, resolveBoard, type KanbanColumn } from './kanbanModel'
import { useKanbanMove, type PendingDialog } from './useKanbanMove'

export interface KanbanBoardProps {
  entity: EntityMeta
  /** Board name (`KanbanMeta.name`). */
  board: string
  /** The list's filter (column filters + search) and sort, shared with the grid. */
  filter: Criteria | null
  sort: readonly SortSpec[]
  /** Cards per column page. */
  pageSize?: number
  /** Opens a card (the shell's view strategy decides: page, drawer, split or tab). */
  onOpen?: (row: Row) => void
}

/**
 * A Kanban board of a list: one column per enum value with its own paged cards and counts (`groupBy` the member, same filter). Cards move
 * by drag & drop or the card menu ("Move to…"); illegal targets are refused before the drop (transitions from meta, guards and object
 * permissions once the card's object is loaded), and the server has the last word (errors roll the card back with a message).
 */
export function KanbanBoard({ entity, board: name, filter, sort, pageSize = 50, onOpen }: KanbanBoardProps) {
  const meta = (entity.kanbans ?? []).find((b) => b.name === name)
  const board = meta ? resolveBoard(entity, meta) : null
  if (!board) return null
  return <ResolvedBoard key={name} entity={entity} board={board} filter={filter} sort={sort} pageSize={pageSize} onOpen={onOpen} />
}

function ResolvedBoard({ entity, board, filter, sort, pageSize, onOpen }: Omit<KanbanBoardProps, 'board'> & { board: NonNullable<ReturnType<typeof resolveBoard>>; pageSize: number }) {
  const moves = useKanbanMove(entity, board)
  const counts = useGroups(entity, countsRequest(entity, board, filter))
  const perColumn = columnCounts(board, counts.data?.groups)
  const [drag, setDrag] = useState<{ key: string; row: Row } | null>(null)
  const fields = cardColumns(entity, board)
  const movable = boardMovable(board)
  const { objectOf, pending, keyOf } = moves

  // Optimistic counts: pending moves leave their source column and join the target.
  const shown: Record<string, number> = { ...perColumn }
  if (counts.data) {
    for (const [, m] of pending) {
      const from = columnOf(board, m.row)
      if (from && from.name !== m.to) {
        shown[from.name] = Math.max(0, (shown[from.name] ?? 0) - 1)
        shown[m.to] = (shown[m.to] ?? 0) + 1
      }
    }
  }

  const dropState = (column: KanbanColumn): DropState => {
    if (!drag) return 'idle'
    const from = columnOf(board, drag.row)
    if (from?.name === column.name) return 'source'
    return canMove(entity, board, drag.row, column, objectOf(drag.row)) ? 'allowed' : 'refused'
  }

  const renderCard = (row: Row) => {
    const k = keyOf(row)
    const target = pending.get(k)?.to
    const column = board.columns.find((c) => c.name === target) ?? columnOf(board, row)
    if (!column) return null
    return (
      <KanbanCard
        key={k}
        entity={entity}
        board={board}
        row={row}
        rowKey={k}
        fields={fields}
        column={column}
        movable={movable}
        pending={pending.has(k)}
        allowed={(to) => canMove(entity, board, row, to, objectOf(row))}
        onOpen={onOpen}
        onMove={(to) => moves.move(row, to)}
        onPrepare={() => void moves.load(row)}
        onDragStart={() => setDrag({ key: k, row })}
        onDragEnd={() => setDrag(null)}
      />
    )
  }

  return (
    <Stack gap={4}>
      <Text fz="xs" c="dimmed" data-testid="keel-kanban-hint">
        {movable ? t('kanban.dragHint') : t('kanban.readOnly')}
      </Text>
      <div
        className="keel-kanban"
        data-testid="keel-kanban"
        data-board={board.meta.name}
        data-mode={board.mode.kind}
        data-dragging={drag ? '1' : undefined}
        role="group"
        aria-label={t('kanban.label', { entity: entity.caption, member: board.member.caption })}
      >
        {board.columns.map((column) => (
          <KanbanColumnView
            key={column.name}
            entity={entity}
            board={board}
            column={column}
            filter={filter}
            sort={sort}
            pageSize={pageSize}
            count={counts.data ? (shown[column.name] ?? 0) : undefined}
            pending={pending}
            keyOf={keyOf}
            drop={dropState(column)}
            onDrop={() => {
              const d = drag
              setDrag(null)
              if (d) moves.move(d.row, column)
            }}
            renderCard={renderCard}
          />
        ))}
      </div>
      <ReasonDialog dialog={moves.dialog} onClose={moves.confirm} />
    </Stack>
  )
}

/** Reason / confirmation of a transition started by a drop or the card menu; cancelling puts the card back. */
function ReasonDialog({ dialog, onClose }: { dialog: PendingDialog | null; onClose: (reason: string | null) => void }) {
  const [reason, setReason] = useState('')
  const [error, setError] = useState<string | null>(null)
  const action = dialog?.action
  const required = !!action?.transition?.requireReason
  const close = (value: string | null) => {
    setReason('')
    setError(null)
    onClose(value)
  }
  const submit = () => {
    const text = reason.trim()
    if (required && text.length === 0) return setError(t('state.reasonRequired'))
    if (text.length > MAX_REASON_LENGTH) return setError(t('state.reasonTooLong', { max: MAX_REASON_LENGTH }))
    close(text)
  }
  return (
    <Modal opened={!!dialog} onClose={() => close(null)} title={action?.caption} centered data-testid="keel-kanban-dialog"
      closeButtonProps={{ 'aria-label': t('common.close') }}>
      <form
        noValidate
        onSubmit={(e) => {
          e.preventDefault()
          submit()
        }}
      >
        <Stack gap="md">
          {action?.confirmation ? <Text fz="sm">{action.confirmation}</Text> : null}
          <Textarea
            label={t('state.reason')}
            placeholder={t('state.reasonPlaceholder')}
            required={required}
            value={reason}
            onChange={(e) => {
              setReason(e.currentTarget.value)
              setError(null)
            }}
            error={error}
            autosize
            minRows={2}
            maxLength={MAX_REASON_LENGTH}
            data-autofocus
            data-testid="keel-kanban-reason"
          />
          <Group justify="flex-end" gap="xs">
            <Button variant="default" size="xs" onClick={() => close(null)}>
              {t('common.cancel')}
            </Button>
            <Button type="submit" size="xs" data-testid="keel-kanban-confirm">
              {action?.caption}
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
