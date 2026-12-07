import { ActionIcon, Group, Menu, Paper, Stack, Text } from '@mantine/core'
import { IconArrowRight, IconDots, IconExternalLink } from '@tabler/icons-react'
import type { DragEvent, KeyboardEvent } from 'react'
import type { EntityMeta, Row } from '../../api/types'
import { formatValue } from '../../format'
import { t } from '../../i18n/i18n'
import { displayMember, type ListColumn } from '../../model'
import { CellValue } from '../list/columns'
import type { Board, KanbanColumn } from './kanbanModel'

export interface KanbanCardProps {
  entity: EntityMeta
  board: Board
  row: Row
  rowKey: string
  fields: readonly ListColumn[]
  /** The card's current column (its own column is never a target). */
  column: KanbanColumn
  movable: boolean
  pending: boolean
  /** Whether the card may move to a column (meta + the loaded object's guards and permissions). */
  allowed: (to: KanbanColumn) => boolean
  onOpen?: (row: Row) => void
  onMove: (to: KanbanColumn) => void
  /** Loads the object (guards, `$canWrite`) when a drag starts or the menu opens. */
  onPrepare: () => void
  onDragStart: () => void
  onDragEnd: () => void
}

/** One card: the display member, a few card members, a menu (Open, Move to…) and drag & drop when the caller may move it. */
export function KanbanCard(p: KanbanCardProps) {
  const display = displayMember(p.entity)
  const title = display ? formatValue(p.row[display.name], display.dataType, display) : p.rowKey
  const { onOpen, row } = p
  const open = onOpen ? () => onOpen(row) : undefined
  const targets = p.board.columns.filter((c) => c.name !== p.column.name)

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if (e.target !== e.currentTarget) return
    if (e.key === 'Enter' && open) {
      e.preventDefault()
      open()
    }
  }
  const onDragStart = (e: DragEvent<HTMLDivElement>) => {
    e.dataTransfer.effectAllowed = 'move'
    e.dataTransfer.setData('text/plain', p.rowKey)
    p.onPrepare()
    p.onDragStart()
  }

  return (
    <Paper
      className="keel-kanban-card"
      withBorder
      radius="sm"
      p="xs"
      tabIndex={0}
      role="listitem"
      aria-label={title}
      aria-busy={p.pending || undefined}
      data-testid="keel-kanban-card"
      data-key={p.rowKey}
      data-pending={p.pending || undefined}
      draggable={p.movable && !p.pending}
      onDragStart={p.movable ? onDragStart : undefined}
      onDragEnd={p.onDragEnd}
      onDoubleClick={open}
      onKeyDown={onKeyDown}
    >
      <Group justify="space-between" wrap="nowrap" gap={4} align="flex-start">
        <Text fz="sm" fw={600} className="keel-kanban-card-title" lineClamp={2}>
          {open ? (
            <a href="#" className="keel-kanban-card-link" onClick={(e) => {
                e.preventDefault()
                open()
              }} data-testid="keel-kanban-card-open">
              {title}
            </a>
          ) : (
            title
          )}
        </Text>
        <Menu position="bottom-end" shadow="md" withinPortal onOpen={p.onPrepare}>
          <Menu.Target>
            <ActionIcon variant="subtle" color="gray" size="sm" aria-label={t('kanban.cardMenu', { caption: title })} data-testid="keel-kanban-card-menu">
              <IconDots size={14} />
            </ActionIcon>
          </Menu.Target>
          <Menu.Dropdown>
            {open ? (
              <Menu.Item leftSection={<IconExternalLink size={14} />} onClick={open}>
                {t('kanban.open')}
              </Menu.Item>
            ) : null}
            {p.movable ? (
              <>
                <Menu.Label>{t('kanban.moveTo')}</Menu.Label>
                {targets.map((c) => {
                  const enabled = !p.pending && p.allowed(c)
                  return (
                    <Menu.Item
                      key={c.name}
                      leftSection={<IconArrowRight size={14} />}
                      disabled={!enabled}
                      title={enabled ? undefined : t('kanban.refused', { column: c.caption })}
                      onClick={() => p.onMove(c)}
                      data-testid={`keel-kanban-move-${c.name}`}
                    >
                      {c.caption}
                    </Menu.Item>
                  )
                })}
              </>
            ) : null}
          </Menu.Dropdown>
        </Menu>
      </Group>
      {p.fields.length > 0 ? (
        <Stack gap={2} mt={4}>
          {p.fields.map((f) => {
            const value = p.row[f.field]
            if (value === null || value === undefined || value === '') return null
            return (
              <Group key={f.id} gap={6} wrap="nowrap" className="keel-kanban-card-field" data-member={f.id}>
                <Text fz="xs" c="dimmed" span>
                  {f.caption}
                </Text>
                <div className="keel-kanban-card-value">
                  <CellValue value={value} column={f} row={p.row} entity={p.entity} />
                </div>
              </Group>
            )
          })}
        </Stack>
      ) : null}
    </Paper>
  )
}
