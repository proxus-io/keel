import { ActionIcon, Group, Paper, Select, Text, Tooltip } from '@mantine/core'
import { IconStack2, IconTrash } from '@tabler/icons-react'
import { t } from '../../../i18n/i18n'
import type { SetChoice } from '../../../objectSets/objectSetModel'
import type { FilterSet } from './filterTree'

export interface SetRowProps {
  node: FilterSet
  /** The sets the caller may use for this entity (a set no longer offered stays selectable by name until changed). */
  sets: readonly SetChoice[]
  invalid: boolean
  onChange: (next: FilterSet) => void
  onRemove: () => void
}

/** An "In object set" condition: the set (evaluated by the server with the caller's permissions) and a remove button. */
export function SetRow({ node, sets, invalid, onChange, onRemove }: SetRowProps) {
  const known = sets.some((s) => s.name === node.set)
  const data = [...sets.map((s) => ({ value: s.name, label: s.caption })), ...(known ? [] : [{ value: node.set, label: node.display ?? node.set }])]
  return (
    <Paper withBorder p="xs" radius="sm" className="keel-filter-set" data-testid="keel-filter-set" data-invalid={invalid || undefined}>
      <Group gap="xs" justify="space-between" wrap="nowrap">
        <Group gap="xs" wrap="nowrap">
          <IconStack2 size={14} aria-hidden />
          <Text fz="sm">{t('filter.set.label')}</Text>
          <Select
            size="xs"
            w={260}
            aria-label={t('filter.set.choose')}
            searchable
            allowDeselect={false}
            data={data}
            value={node.set}
            error={invalid}
            onChange={(name) => {
              const choice = sets.find((s) => s.name === name)
              if (choice) onChange({ ...node, set: choice.name, display: choice.caption })
            }}
            comboboxProps={{ withinPortal: true }}
            data-testid="keel-filter-set-name"
          />
        </Group>
        <Tooltip label={t('filter.set.remove')}>
          <ActionIcon variant="subtle" color="gray" onClick={onRemove} aria-label={t('filter.set.remove')} data-testid="keel-filter-set-remove">
            <IconTrash size={14} />
          </ActionIcon>
        </Tooltip>
      </Group>
    </Paper>
  )
}
