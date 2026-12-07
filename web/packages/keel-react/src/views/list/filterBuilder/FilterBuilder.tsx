import { ActionIcon, Button, Checkbox, Group, Paper, SegmentedControl, Stack, Text, Tooltip } from '@mantine/core'
import { IconLink, IconPlus, IconSitemap, IconStack2, IconTrash } from '@tabler/icons-react'
import type { MemberMeta } from '../../../api/types'
import { t } from '../../../i18n/i18n'
import type { SetChoice } from '../../../objectSets/objectSetModel'
import { ConditionRow } from './ConditionRow'
import { addChild, updateNode } from './filterStore'
import {
  countConditions,
  emptyGroup,
  MAX_CONDITIONS,
  MAX_DEPTH,
  MAX_RELATION_DEPTH,
  newCondition,
  newRelation,
  newSet,
  relationEnds,
  relationTarget,
  type FilterGroup,
  type FilterScope,
} from './filterTree'
import { RelationRow } from './RelationRow'
import { SetRow } from './SetRow'

export interface FilterBuilderProps {
  value: FilterGroup
  onChange: (next: FilterGroup) => void
  fields: readonly MemberMeta[]
  /** Ids of incomplete / invalid conditions (highlighted). */
  invalid: ReadonlySet<string>
  /** The filtered entity and the other entities' meta: enables related conditions ("Add related condition"). */
  scope?: FilterScope
  /** Object sets of the filtered entity the caller may use: enables "In object set…" (outside related conditions). */
  sets?: readonly SetChoice[]
}

/**
 * Editor of a nested AND / OR / NOT condition tree (at most {@link MAX_DEPTH} group levels and {@link MAX_CONDITIONS} conditions) with
 * related conditions (at most {@link MAX_RELATION_DEPTH} nested) when a `scope` is given.
 */
export function FilterBuilder({ value, onChange, fields, invalid, scope, sets = [] }: FilterBuilderProps) {
  if (fields.length === 0 && relationEnds(scope).length === 0 && sets.length === 0) return <Text c="dimmed" fz="sm">{t('filter.noFields')}</Text>
  const full = countConditions(value) >= MAX_CONDITIONS
  return (
    <Stack gap="xs" data-testid="keel-filter-tree">
      <GroupEditor group={value} root={value} level={1} relationLevel={0} onChange={onChange} fields={fields} scope={scope} invalid={invalid} full={full} sets={sets} />
      <Text c="dimmed" fz="xs">
        {t('filter.limit', { max: MAX_CONDITIONS, depth: MAX_DEPTH })}
      </Text>
    </Stack>
  )
}

interface GroupEditorProps {
  group: FilterGroup
  root: FilterGroup
  level: number
  /** Related conditions this group is nested in. */
  relationLevel: number
  onChange: (next: FilterGroup) => void
  fields: readonly MemberMeta[]
  scope: FilterScope | undefined
  invalid: ReadonlySet<string>
  full: boolean
  onRemove?: () => void
  /** Offered only at relation level 0. */
  sets?: readonly SetChoice[]
}

function GroupEditor({ group, root, level, relationLevel, onChange, fields, scope, invalid, full, onRemove, sets = [] }: GroupEditorProps) {
  const firstSet = relationLevel === 0 ? sets[0] : undefined
  const first = fields[0]
  const firstEnd = relationLevel < MAX_RELATION_DEPTH && level < MAX_DEPTH ? relationEnds(scope)[0] : undefined
  const update = (next: FilterGroup) => onChange(updateNode(root, group.id, () => next))
  return (
    <Paper
      withBorder
      p="xs"
      radius="sm"
      className="keel-filter-group"
      data-testid="keel-filter-group"
      data-level={level}
      bg={level % 2 === 0 ? 'var(--mantine-color-default-hover)' : undefined}
    >
      <Stack gap={6}>
        <Group gap="xs" justify="space-between" wrap="nowrap">
          <Group gap="xs" wrap="nowrap">
            <SegmentedControl
              size="xs"
              aria-label={t('filter.groupOperator')}
              data={[
                { value: 'and', label: t('filter.and') },
                { value: 'or', label: t('filter.or') },
              ]}
              value={group.op}
              onChange={(op) => update({ ...group, op: op as 'and' | 'or' })}
              data-testid="keel-filter-group-op"
            />
            <Checkbox
              size="xs"
              label={t('filter.not')}
              checked={!!group.not}
              onChange={(e) => update({ ...group, not: e.currentTarget.checked || undefined })}
              data-testid="keel-filter-group-not"
            />
          </Group>
          {onRemove && (
            <Tooltip label={t('filter.removeGroup')}>
              <ActionIcon variant="subtle" color="gray" onClick={onRemove} aria-label={t('filter.removeGroup')} data-testid="keel-filter-group-remove">
                <IconTrash size={14} />
              </ActionIcon>
            </Tooltip>
          )}
        </Group>
        {group.children.length === 0 && (
          <Text c="dimmed" fz="sm">
            {t('filter.empty')}
          </Text>
        )}
        {group.children.map((child) => {
          if (child.kind === 'set') {
            return (
              <SetRow
                key={child.id}
                node={child}
                sets={sets}
                invalid={invalid.has(child.id)}
                onChange={(next) => onChange(updateNode(root, child.id, () => next))}
                onRemove={() => onChange(updateNode(root, child.id, () => null))}
              />
            )
          }
          if (child.kind === 'relation') {
            const target = relationTarget(scope, child.relation)
            return (
              <RelationRow
                key={child.id}
                relation={child}
                scope={scope}
                invalid={invalid.has(child.id)}
                onChange={(next) => onChange(updateNode(root, child.id, () => next))}
                onRemove={() => onChange(updateNode(root, child.id, () => null))}
              >
                {target && (
                  <GroupEditor
                    group={child.where}
                    root={root}
                    level={level + 1}
                    relationLevel={relationLevel + 1}
                    onChange={onChange}
                    fields={target.fields}
                    scope={target.scope}
                    invalid={invalid}
                    full={full}
                  />
                )}
              </RelationRow>
            )
          }
          return child.kind === 'group' ? (
            <GroupEditor
              key={child.id}
              group={child}
              root={root}
              level={level + 1}
              relationLevel={relationLevel}
              onChange={onChange}
              fields={fields}
              scope={scope}
              invalid={invalid}
              full={full}
              sets={relationLevel === 0 ? sets : []}
              onRemove={() => onChange(updateNode(root, child.id, () => null))}
            />
          ) : (
            <ConditionRow
              key={child.id}
              condition={child}
              fields={fields}
              invalid={invalid.has(child.id)}
              onChange={(next) => onChange(updateNode(root, child.id, () => next))}
              onRemove={() => onChange(updateNode(root, child.id, () => null))}
              business={!!scope?.entity.businessZone}
            />
          )
        })}
        <Group gap="xs">
          <Button
            size="xs"
            variant="subtle"
            leftSection={<IconPlus size={14} />}
            disabled={full || !first}
            onClick={() => first && onChange(addChild(root, group.id, newCondition(first)))}
            data-testid="keel-filter-add-condition"
          >
            {t('filter.addCondition')}
          </Button>
          {level < MAX_DEPTH && (
            <Button
              size="xs"
              variant="subtle"
              leftSection={<IconSitemap size={14} />}
              disabled={full || !first}
              onClick={() => {
                if (!first) return
                const nested = emptyGroup(group.op === 'and' ? 'or' : 'and')
                nested.children.push(newCondition(first))
                onChange(addChild(root, group.id, nested))
              }}
              data-testid="keel-filter-add-group"
            >
              {t('filter.addGroup')}
            </Button>
          )}
          {firstEnd && (
            <Button
              size="xs"
              variant="subtle"
              leftSection={<IconLink size={14} />}
              disabled={full}
              onClick={() => onChange(addChild(root, group.id, newRelation(firstEnd)))}
              data-testid="keel-filter-add-relation"
            >
              {t('filter.relation.add')}
            </Button>
          )}
          {firstSet && (
            <Button
              size="xs"
              variant="subtle"
              leftSection={<IconStack2 size={14} />}
              disabled={full}
              onClick={() => onChange(addChild(root, group.id, newSet(firstSet.name, firstSet.caption)))}
              data-testid="keel-filter-add-set"
            >
              {t('filter.set.add')}
            </Button>
          )}
        </Group>
      </Stack>
    </Paper>
  )
}
