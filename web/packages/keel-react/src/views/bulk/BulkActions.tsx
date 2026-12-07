import { Badge, Button, Group } from '@mantine/core'
import { IconEdit, IconTrash } from '@tabler/icons-react'
import { useState } from 'react'
import type { Criteria } from '../../api/criteriaTypes'
import type { EntityMeta } from '../../api/types'
import { formatNumber } from '../../format'
import { t } from '../../i18n/i18n'
import { BulkEditDialog } from './BulkEditDialog'
import { canBulkDelete, canBulkEdit } from './bulkModel'

export interface BulkActionsProps {
  entity: EntityMeta
  selectedIds: readonly string[]
  filter: Criteria | null
  total?: number
  onDone?: () => void
}

/** List toolbar: "N selected" plus "Edit selected" / "Delete selected" (bulk-enabled entities only). */
export function BulkActions({ entity, selectedIds, filter, total, onDone }: BulkActionsProps) {
  const [op, setOp] = useState<'edit' | 'delete' | null>(null)
  const edit = canBulkEdit(entity)
  const remove = canBulkDelete(entity)
  if (!edit && !remove) return null
  const count = selectedIds.length
  return (
    <Group gap={6} wrap="nowrap">
      {count > 0 ? (
        <Badge variant="light" radius="sm" tt="none" data-testid="keel-bulk-count">
          {t('common.selectedCount', { count: formatNumber(count, 'int64') })}
        </Badge>
      ) : null}
      {edit ? (
        <Button size="xs" variant="default" leftSection={<IconEdit size={14} />} onClick={() => setOp('edit')} data-testid="keel-bulk-edit">
          {count > 0 ? t('bulk.editSelected') : t('bulk.editAll')}
        </Button>
      ) : null}
      {remove && count > 0 ? (
        <Button size="xs" variant="default" color="red" leftSection={<IconTrash size={14} />} onClick={() => setOp('delete')} data-testid="keel-bulk-delete">
          {t('bulk.deleteSelected')}
        </Button>
      ) : null}
      {op ? (
        <BulkEditDialog entity={entity} op={op} selectedIds={selectedIds} filter={filter} total={total} onClose={() => setOp(null)} onDone={onDone} />
      ) : null}
    </Group>
  )
}
