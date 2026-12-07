import { ActionIcon, Checkbox, Group, Paper, SegmentedControl, Select, Stack, Text, Tooltip } from '@mantine/core'
import { IconLink, IconTrash } from '@tabler/icons-react'
import type { ReactNode } from 'react'
import { t } from '../../../i18n/i18n'
import { emptyGroup, relationEnds, relationTarget, type FilterRelation, type FilterScope } from './filterTree'

export interface RelationRowProps {
  relation: FilterRelation
  /** Scope of the entity the related condition belongs to (its relation ends). */
  scope: FilterScope | undefined
  invalid: boolean
  onChange: (next: FilterRelation) => void
  onRemove: () => void
  /** The nested condition group over the related entity (rendered by the group editor). */
  children?: ReactNode
}

/**
 * A related condition: the relation end, any / none, a second hop for transitive self relations, and a nested condition group over
 * the related entity's fields (an empty group: any related object).
 */
export function RelationRow({ relation, scope, invalid, onChange, onRemove, children }: RelationRowProps) {
  const ends = relationEnds(scope)
  const target = relationTarget(scope, relation.relation)
  const transitive = !!target?.end.transitive
  const label = (caption: string, entityId: string) =>
    t('filter.relation.target', { relation: caption, entity: scope?.entityOf(entityId)?.caption ?? entityId })
  return (
    <Paper withBorder p="xs" radius="sm" className="keel-filter-relation" data-testid="keel-filter-relation" data-invalid={invalid || undefined}>
      <Stack gap={6}>
        <Group gap="xs" justify="space-between" wrap="nowrap">
          <Group gap="xs" wrap="nowrap">
            <IconLink size={14} aria-hidden />
            <Select
              size="xs"
              w={240}
              aria-label={t('filter.relation.end')}
              searchable
              allowDeselect={false}
              data={ends.map((e) => ({ value: e.name, label: label(e.caption, e.entityId) }))}
              value={target ? target.end.name : null}
              error={!target && invalid}
              onChange={(name) => {
                if (name && name !== relation.relation) onChange({ ...relation, relation: name, depth: undefined, where: emptyGroup('and') })
              }}
              comboboxProps={{ withinPortal: true }}
              data-testid="keel-filter-relation-end"
            />
            <SegmentedControl
              size="xs"
              aria-label={t('filter.relation.mode')}
              data={[
                { value: 'any', label: t('filter.relation.any') },
                { value: 'none', label: t('filter.relation.none') },
              ]}
              value={relation.op}
              onChange={(op) => onChange({ ...relation, op: op === 'none' ? 'none' : 'any' })}
              data-testid="keel-filter-relation-op"
            />
            {transitive && (
              <Checkbox
                size="xs"
                label={t('filter.relation.depth')}
                checked={relation.depth === 2}
                onChange={(e) => onChange({ ...relation, depth: e.currentTarget.checked ? 2 : undefined })}
                data-testid="keel-filter-relation-depth"
              />
            )}
          </Group>
          <Tooltip label={t('filter.relation.remove')}>
            <ActionIcon variant="subtle" color="gray" onClick={onRemove} aria-label={t('filter.relation.remove')} data-testid="keel-filter-relation-remove">
              <IconTrash size={14} />
            </ActionIcon>
          </Tooltip>
        </Group>
        {target && (
          <Text c="dimmed" fz="xs">
            {t('filter.relation.where', { entity: target.entity.caption })}
          </Text>
        )}
        {target && children}
      </Stack>
    </Paper>
  )
}
