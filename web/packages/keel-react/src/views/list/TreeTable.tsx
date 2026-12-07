import { ActionIcon, Box, Button, Group, Loader, Table, Text } from '@mantine/core'
import { IconChevronDown, IconChevronRight } from '@tabler/icons-react'
import { useState } from 'react'
import { errorMessage } from '../../api/client'
import { HAS_CHILDREN, useTreeLevel } from '../../api/treeHooks'
import type { EntityMeta, Row, SortSpec } from '../../api/types'
import type { ListColumn } from '../../model'
import { t } from '../../i18n/i18n'
import { CellValue, columnWidth, isRightAligned } from './columns'
import { rowHeights, type Density } from './GridTable'
import { pinOffsets, stickyStyle, type GridLayout } from './gridLayout'

const INDENT = 20

export interface TreeTableProps {
  entity: EntityMeta
  /** Visible columns, in order; the first one carries the indentation and the expand toggle. */
  columns: readonly ListColumn[]
  sort: readonly SortSpec[]
  density: Density
  onRowOpen?: (row: Row) => void
  /** The list's column layout: user widths and frozen columns (columns are already in display order). */
  layout?: GridLayout
}

/** Sticky offsets and fixed widths when the user resized or froze columns; otherwise the tree keeps its automatic layout. */
type Geometry = { widths: Map<string, number>; pins: ReturnType<typeof pinOffsets> } | null

interface LevelProps extends TreeTableProps {
  parent: string | null
  depth: number
  expanded: ReadonlySet<string>
  onToggle: (key: string) => void
  geometry: Geometry
}

const cellProps = (geometry: Geometry, id: string, align: 'right' | undefined) => {
  const pinned = geometry?.pins.get(id)
  return {
    className: pinned ? (pinned.edge ? 'keel-pinned keel-pinned-edge' : 'keel-pinned') : undefined,
    'data-pinned': pinned?.side,
    style: { textAlign: align, ...stickyStyle(pinned) },
  }
}

/**
 * Tree list of a tree entity (meta `hierarchy`): one level is loaded per expanded node (`"tree":{"parent":..}` queries, keyset
 * paged), so a large tree costs only what is open. The tree is the caller's visible tree: nodes whose parent is unreadable are
 * roots, and `$hasChildren` counts only readable children. Sorting applies within each level.
 */
export function TreeTable(p: TreeTableProps) {
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(() => new Set())
  const onToggle = (key: string) =>
    setExpanded((prev) => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  const layout = p.layout
  const custom = !!layout && (Object.keys(layout.sizing).length > 0 || layout.pinning.start.length + layout.pinning.end.length > 0)
  const widths = new Map(p.columns.map((c) => [c.id, layout?.sizing[c.id] ?? columnWidth(p.entity, c)]))
  const geometry: Geometry = custom && layout
    ? { widths, pins: pinOffsets(p.columns.map((c) => c.id), (id) => widths.get(id) ?? 0, layout.pinning) }
    : null
  const totalWidth = [...widths.values()].reduce((a, b) => a + b, 0)
  return (
    <Box className="keel-tree-scroll" style={{ overflow: 'auto', maxHeight: 'calc(100vh - 220px)' }}>
      <Table
        role="treegrid"
        aria-label={t('tree.label', { entity: p.entity.caption })}
        data-testid="keel-tree"
        highlightOnHover
        stickyHeader
        verticalSpacing={p.density === 'compact' ? 2 : p.density === 'comfortable' ? 8 : 4}
        className={geometry ? 'keel-tree-fixed' : undefined}
        style={geometry ? { tableLayout: 'fixed', width: totalWidth, minWidth: '100%' } : undefined}
      >
        <Table.Thead>
          <Table.Tr>
            {p.columns.map((c) => {
              const props = cellProps(geometry, c.id, isRightAligned(c.dataType) ? 'right' : undefined)
              return (
                <Table.Th key={c.id} {...props} style={{ ...props.style, width: geometry?.widths.get(c.id) }}>
                  {c.caption}
                </Table.Th>
              )
            })}
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          <TreeLevel {...p} parent={null} depth={0} expanded={expanded} onToggle={onToggle} geometry={geometry} />
        </Table.Tbody>
      </Table>
    </Box>
  )
}

function TreeLevel(p: LevelProps) {
  const level = useTreeLevel(p.entity, p.parent, p.sort)
  const key = p.entity.key
  const span = Math.max(1, p.columns.length)
  const pad = p.depth * INDENT + 28
  if (level.isLoading) {
    return (
      <Table.Tr data-testid="keel-tree-loading">
        <Table.Td colSpan={span} style={{ paddingLeft: pad }}>
          <Group gap="xs">
            <Loader size="xs" />
            <Text fz="sm">{t('common.loadingEllipsis')}</Text>
          </Group>
        </Table.Td>
      </Table.Tr>
    )
  }
  if (level.error) {
    return (
      <Table.Tr data-testid="keel-tree-error">
        <Table.Td colSpan={span} style={{ paddingLeft: pad }}>
          <Group gap="xs">
            <Text fz="sm" c="red">
              {errorMessage(level.error)}
            </Text>
            <Button size="compact-xs" variant="light" onClick={() => void level.refetch()}>
              {t('common.retry')}
            </Button>
          </Group>
        </Table.Td>
      </Table.Tr>
    )
  }
  const rows = level.data?.pages.flatMap((page) => page.rows) ?? []
  if (rows.length === 0 && p.depth === 0) {
    return (
      <Table.Tr>
        <Table.Td colSpan={span}>
          <Text fz="sm" py="sm">
            {t('tree.noRows')}
          </Text>
        </Table.Td>
      </Table.Tr>
    )
  }
  return (
    <>
      {rows.map((row, index) => {
        const id = key ? String(row[key]) : `${p.parent ?? ''}:${index}`
        const hasChildren = row[HAS_CHILDREN] === true
        const open = hasChildren && p.expanded.has(id)
        const caption = p.entity.display ? String(row[p.entity.display] ?? '') : id
        return (
          <TreeNode
            key={id}
            {...p}
            row={row}
            id={id}
            caption={caption}
            hasChildren={hasChildren}
            open={open}
          />
        )
      })}
      {level.hasNextPage ? (
        <Table.Tr data-testid="keel-tree-more">
          <Table.Td colSpan={span} style={{ paddingLeft: pad }}>
            <Button
              size="compact-xs"
              variant="subtle"
              loading={level.isFetchingNextPage}
              onClick={() => void level.fetchNextPage()}
            >
              {t('tree.loadMore')}
            </Button>
          </Table.Td>
        </Table.Tr>
      ) : null}
    </>
  )
}

function TreeNode(p: LevelProps & { row: Row; id: string; caption: string; hasChildren: boolean; open: boolean }) {
  const { row, id, open } = p
  const height = rowHeights[p.density]
  const onRowOpen = p.onRowOpen
  return (
    <>
      <Table.Tr
        data-testid="keel-tree-row"
        data-key={id}
        data-depth={p.depth}
        aria-level={p.depth + 1}
        aria-expanded={p.hasChildren ? open : undefined}
        style={{ height, cursor: onRowOpen ? 'pointer' : undefined }}
        onClick={onRowOpen ? () => onRowOpen(row) : undefined}
      >
        {p.columns.map((c, i) => (
          <Table.Td key={c.id} {...cellProps(p.geometry, c.id, isRightAligned(c.dataType) ? 'right' : undefined)}>
            {i === 0 ? (
              <Group gap={4} wrap="nowrap" style={{ paddingLeft: p.depth * INDENT }}>
                {p.hasChildren ? (
                  <ActionIcon
                    size="sm"
                    variant="subtle"
                    color="gray"
                    data-testid="keel-tree-toggle"
                    aria-label={t(open ? 'tree.collapse' : 'tree.expand', { caption: p.caption })}
                    onClick={(e) => {
                      e.stopPropagation()
                      p.onToggle(id)
                    }}
                  >
                    {open ? <IconChevronDown size={14} /> : <IconChevronRight size={14} />}
                  </ActionIcon>
                ) : (
                  <Box w={22} />
                )}
                <CellValue value={row[c.field]} column={c} row={row} entity={p.entity} />
              </Group>
            ) : (
              <CellValue value={row[c.field]} column={c} row={row} entity={p.entity} />
            )}
          </Table.Td>
        ))}
      </Table.Tr>
      {open ? <TreeLevel {...p} parent={id} depth={p.depth + 1} /> : null}
    </>
  )
}
