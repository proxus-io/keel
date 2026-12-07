import { Badge, Group, Stack, Table, Text, Tooltip, UnstyledButton } from '@mantine/core'
import type { SecurityMatrix, SecurityMatrixCell } from '../api/types'
import { t } from '../i18n/i18n'
import { cellIndex, cellStyle, matrixColumns, matrixOperations } from './explain'

export interface MatrixTableProps {
  matrix: SecurityMatrix
  /** A cell was clicked: open Explain for its roles and entity. */
  onPick: (cell: SecurityMatrixCell) => void
}

function Cell({ cell, caption, onPick }: { cell: SecurityMatrixCell; caption: string; onPick: (cell: SecurityMatrixCell) => void }) {
  const summary = matrixOperations.map(({ op, letter }) => `${letter}: ${t(cellStyle(cell[op]).label)}`).join(', ')
  return (
    <Tooltip label={t('security.cellHint', { role: cell.role, entity: caption })} openDelay={400}>
      <UnstyledButton
        onClick={() => onPick(cell)}
        aria-label={`${cell.role} · ${caption}: ${summary}`}
        data-testid={`keel-matrix-cell-${cell.role}-${cell.entity}`}
        data-read={cell.read}
        style={{ display: 'block', width: '100%' }}
      >
        <Stack gap={2}>
          <Group gap={2} wrap="nowrap">
            {matrixOperations.map(({ op, letter }) => {
              const style = cellStyle(cell[op])
              return (
                <Text
                  key={op}
                  component="span"
                  fz="xs"
                  fw={700}
                  ff="monospace"
                  c={style.color === 'gray' || style.color === 'dark' ? 'dimmed' : `${style.color}.7`}
                  td={style.strike ? 'line-through' : undefined}
                  title={`${letter}: ${t(style.label)}`}
                  data-value={cell[op]}
                >
                  {cell[op] === 'na' ? '·' : letter}
                </Text>
              )
            })}
          </Group>
          {cell.memberDenies.length > 0 ? (
            <Group gap={2}>
              {cell.memberDenies.map((member) => (
                <Badge key={member} size="xs" color="red" variant="light" radius="sm" tt="none" title={t('security.memberDenies', { members: member })}>
                  −{member}
                </Badge>
              ))}
            </Group>
          ) : null}
          {cell.deniedActions.length > 0 ? (
            <Text fz={10} c="red.7" title={t('security.deniedActions', { actions: cell.deniedActions.join(', ') })}>
              ⊘ {cell.deniedActions.length}
            </Text>
          ) : null}
        </Stack>
      </UnstyledButton>
    </Tooltip>
  )
}

/** The role × entity matrix: entities as rows, roles (and a combined role set) as columns; each cell shows R W C D N H X in color. */
export function MatrixTable({ matrix, onPick }: MatrixTableProps) {
  const columns = matrixColumns(matrix)
  const index = cellIndex([...matrix.cells, ...(matrix.combined?.cells ?? [])])
  return (
    <Stack gap="xs">
      <Text fz="xs" c="dimmed">
        {t('security.legend')}
      </Text>
      <Table.ScrollContainer minWidth={240 + columns.length * 110}>
        <Table withTableBorder withColumnBorders striped highlightOnHover stickyHeader data-testid="keel-security-matrix">
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('security.entity')}</Table.Th>
              {columns.map((column) => (
                <Table.Th key={column.role} data-combined={column.combined || undefined}>
                  {column.combined ? `${t('security.combined')}: ${column.role}` : column.role}
                </Table.Th>
              ))}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {matrix.entities.map((entity) => (
              <Table.Tr key={entity.id}>
                <Table.Td>
                  <Text fz="sm" fw={500}>
                    {entity.caption}
                  </Text>
                  <Text fz={10} c="dimmed" ff="monospace">
                    {entity.id}
                  </Text>
                </Table.Td>
                {columns.map((column) => {
                  const cell = index.get(entity.id)?.get(column.role)
                  return <Table.Td key={column.role}>{cell ? <Cell cell={cell} caption={entity.caption} onPick={onPick} /> : null}</Table.Td>
                })}
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Stack>
  )
}
