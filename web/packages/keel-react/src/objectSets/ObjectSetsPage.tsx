import { ActionIcon, Badge, Button, Group, Loader, Modal, Stack, Table, Text, Title, Tooltip, VisuallyHidden } from '@mantine/core'
import { IconExternalLink, IconLock, IconPencil, IconTrash } from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { errorMessage } from '../api/client'
import { useObjectSetCount, useObjectSets, useWriteObjectSet, type ObjectSetInfo } from '../api/objectSetsApi'
import { useKeel } from '../context'
import { formatNumber } from '../format'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { ObjectSetEditDialog } from './ObjectSetEditDialog'
import { describeTraverse, editable, pageRows, SET_PARAM } from './objectSetModel'

const SCOPE_COLOR = { code: 'gray', tenant: 'blue', user: 'teal' } as const

/** `/_keel/object-sets`: every object set the caller can use, with its count (the caller's), open in list, edit and delete. */
export function ObjectSetsPage() {
  const list = useObjectSets(null)
  const [editing, setEditing] = useState<ObjectSetInfo | null>(null)
  const [deleting, setDeleting] = useState<(ObjectSetInfo & { id: string }) | null>(null)
  const rows = pageRows(list.data?.sets)
  return (
    <Stack gap="md" p="md" data-testid="keel-object-sets">
      <Stack gap={4}>
        <Title order={1} fz="lg" fw={650}>
          {t('objectSets.title')}
        </Title>
        <Text c="dimmed" fz="sm" maw={760}>
          {t('objectSets.intro')}
        </Text>
      </Stack>
      {list.isLoading ? (
        <Group justify="center" mt="xl">
          <Loader size="sm" aria-label={t('common.loading')} />
        </Group>
      ) : list.error ? (
        <ProblemAlert error={list.error} onRetry={() => void list.refetch()} />
      ) : rows.length === 0 ? (
        <Text c="dimmed" fz="sm" data-testid="keel-object-sets-empty">
          {t('objectSets.empty')}
        </Text>
      ) : (
        <Table striped highlightOnHover verticalSpacing="xs" className="keel-object-sets-table">
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('objectSets.col.caption')}</Table.Th>
              <Table.Th>{t('objectSets.col.entity')}</Table.Th>
              <Table.Th>{t('objectSets.col.scope')}</Table.Th>
              <Table.Th>{t('objectSets.col.owner')}</Table.Th>
              <Table.Th ta="right">{t('objectSets.col.count')}</Table.Th>
              <Table.Th>
                <VisuallyHidden>{t('objectSets.col.actions')}</VisuallyHidden>
              </Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {rows.map((set) => (
              <SetRow key={`${set.scope}:${set.name}`} set={set} onEdit={() => setEditing(set)} onDelete={editable(set) ? () => setDeleting(set) : null} />
            ))}
          </Table.Tbody>
        </Table>
      )}
      <ObjectSetEditDialog set={editing} sets={list.data?.sets ?? []} onClose={() => setEditing(null)} />
      <DeleteDialog set={deleting} onClose={() => setDeleting(null)} />
    </Stack>
  )
}

function SetRow({ set, onEdit, onDelete }: { set: ObjectSetInfo; onEdit: () => void; onDelete: (() => void) | null }) {
  const navigate = useNavigate()
  const { readOnly } = useKeel()
  const canChange = editable(set) && !readOnly
  return (
    <Table.Tr data-testid="keel-object-set-row" data-set={set.name} data-scope={set.scope}>
      <Table.Td>
        <Stack gap={0}>
          <Text fz="sm" fw={500}>
            {set.caption}
          </Text>
          <Text c="dimmed" fz="xs" ff="monospace">
            {set.name}
            {set.traverse.length > 0 ? ` · ${t('objectSets.via', { path: describeTraverse(set.traverse) })}` : ''}
          </Text>
        </Stack>
      </Table.Td>
      <Table.Td>{set.targetCaption}</Table.Td>
      <Table.Td>
        <Badge variant="light" color={SCOPE_COLOR[set.scope]} radius="sm" tt="none" leftSection={set.scope === 'code' ? <IconLock size={10} /> : null}>
          {t(`objectSets.scope.${set.scope}`)}
        </Badge>
      </Table.Td>
      <Table.Td>{set.ownerName ?? ''}</Table.Td>
      <Table.Td ta="right">
        <SetCount name={set.name} />
      </Table.Td>
      <Table.Td>
        <Group gap={4} justify="flex-end" wrap="nowrap">
          <Button
            size="compact-xs"
            variant="subtle"
            leftSection={<IconExternalLink size={12} />}
            onClick={() => void navigate({ to: paths.list(set.targetEntity), search: { [SET_PARAM]: set.name } as never })}
            data-testid="keel-object-set-open"
          >
            {t('objectSets.open')}
          </Button>
          {canChange ? (
            <>
              <Tooltip label={t('objectSets.edit')}>
                <ActionIcon variant="subtle" onClick={onEdit} aria-label={t('objectSets.edit')} data-testid="keel-object-set-edit-button">
                  <IconPencil size={14} />
                </ActionIcon>
              </Tooltip>
              <Tooltip label={t('objectSets.delete')}>
                <ActionIcon variant="subtle" color="red" onClick={() => onDelete?.()} aria-label={t('objectSets.delete')} data-testid="keel-object-set-delete">
                  <IconTrash size={14} />
                </ActionIcon>
              </Tooltip>
            </>
          ) : set.scope === 'code' ? (
            <Tooltip label={t('objectSets.readOnly')}>
              <IconLock size={14} aria-label={t('objectSets.readOnly')} />
            </Tooltip>
          ) : null}
        </Group>
      </Table.Td>
    </Table.Tr>
  )
}

function SetCount({ name }: { name: string }) {
  const count = useObjectSetCount(name)
  if (count.isLoading) return <Loader size="xs" />
  return (
    <Text fz="sm" data-testid="keel-object-set-count">
      {count.data === undefined ? '–' : formatNumber(count.data, 'int64')}
    </Text>
  )
}

function DeleteDialog({ set, onClose }: { set: (ObjectSetInfo & { id: string }) | null; onClose: () => void }) {
  const write = useWriteObjectSet()
  const id = set?.id
  const version = set?.version
  const caption = set?.caption ?? ''
  return (
    <Modal opened={!!set} onClose={onClose} title={t('objectSets.deleteTitle')} centered data-testid="keel-object-set-delete-dialog">
      <Stack gap="md">
        <Text fz="sm">{t('objectSets.deleteConfirm', { caption })}</Text>
        {write.error ? <Text c="red" fz="sm">{errorMessage(write.error)}</Text> : null}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            {t('common.cancel')}
          </Button>
          <Button
            color="red"
            loading={write.isPending}
            onClick={() => {
              if (id === undefined || version === undefined) return
              write.mutate({ kind: 'delete', id, version }, { onSuccess: onClose })
            }}
            data-testid="keel-object-set-delete-confirm"
          >
            {t('objectSets.delete')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}
