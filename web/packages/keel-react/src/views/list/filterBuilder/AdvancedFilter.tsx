import { ActionIcon, Alert, Badge, Button, Group, Modal, Tooltip, UnstyledButton } from '@mantine/core'
import { IconAdjustmentsHorizontal, IconX } from '@tabler/icons-react'
import { useState, type ReactNode } from 'react'
import { useObjectSets } from '../../../api/objectSetsApi'
import type { EntityMeta } from '../../../api/types'
import { setChoices } from '../../../objectSets/objectSetModel'
import { t } from '../../../i18n/i18n'
import { FilterBuilder } from './FilterBuilder'
import { useFilterScope } from './filterScope'
import {
  compileFilter,
  describeFilter,
  emptyGroup,
  filterFields,
  invalidConditions,
  newCondition,
  relationEnds,
  withinLimits,
  type FilterGroup,
} from './filterTree'

export interface AdvancedFilterProps {
  entity: EntityMeta
  /** The applied filter (null: none). */
  value: FilterGroup | null
  onChange: (next: FilterGroup | null) => void
}

const SUMMARY_LENGTH = 90

/** Toolbar button opening the advanced (AND / OR / NOT) filter builder. Nothing when the entity has no filterable field. */
export function AdvancedFilterButton({ entity, value, onChange }: AdvancedFilterProps) {
  const [opened, setOpened] = useState(false)
  const scope = useFilterScope(entity)
  const fields = filterFields(entity)
  if (fields.length === 0 && relationEnds(scope).length === 0) return null
  return (
    <>
      <Tooltip label={t('filter.advanced')}>
        <ActionIcon
          variant={value ? 'light' : 'default'}
          size="lg"
          onClick={() => setOpened(true)}
          aria-label={t('filter.advanced')}
          aria-pressed={!!value}
          data-testid="keel-filter-advanced"
        >
          <IconAdjustmentsHorizontal size={16} />
        </ActionIcon>
      </Tooltip>
      <AdvancedFilterDialog entity={entity} value={value} onChange={onChange} opened={opened} onClose={() => setOpened(false)} />
    </>
  )
}

/** The applied advanced filter as a chip: click edits it, × clears it. */
export function AdvancedFilterChip({ entity, value, onChange }: AdvancedFilterProps) {
  const [opened, setOpened] = useState(false)
  const scope = useFilterScope(entity)
  if (!value) return null
  const fields = filterFields(entity)
  const full = describeFilter(value, fields, false, scope)
  const summary = full.length > SUMMARY_LENGTH ? `${full.slice(0, SUMMARY_LENGTH - 1)}…` : full
  return (
    <>
      <Badge
        variant="light"
        size="lg"
        radius="sm"
        tt="none"
        className="keel-filter-chip"
        data-testid="keel-filter-chip"
        style={{ maxWidth: '100%' }}
        rightSection={
          <ActionIcon size="xs" variant="transparent" onClick={() => onChange(null)} aria-label={t('filter.clear')} data-testid="keel-filter-chip-clear">
            <IconX size={12} />
          </ActionIcon>
        }
      >
        <Tooltip label={full} multiline maw={480} disabled={full === summary}>
          <UnstyledButton fz="sm" onClick={() => setOpened(true)} aria-label={t('filter.edit')} data-testid="keel-filter-chip-edit">
            {t('filter.chip', { summary })}
          </UnstyledButton>
        </Tooltip>
      </Badge>
      <AdvancedFilterDialog entity={entity} value={value} onChange={onChange} opened={opened} onClose={() => setOpened(false)} />
    </>
  )
}

export interface AdvancedFilterDialogProps extends AdvancedFilterProps {
  opened: boolean
  onClose: () => void
  /** Shown above the conditions (e.g. a suggestion's explanation and warnings). */
  notice?: ReactNode
}

/** The builder dialog: edits a draft of `value` (the initial conditions) and calls `onChange` on Apply / Clear. */
export function AdvancedFilterDialog({ entity, value, onChange, opened, onClose, notice }: AdvancedFilterDialogProps) {
  return (
    <Modal opened={opened} onClose={onClose} title={t('filter.title', { entity: entity.caption })} size="xl" data-testid="keel-filter-builder">
      {opened && <DialogBody entity={entity} value={value} onChange={onChange} onClose={onClose} notice={notice} />}
    </Modal>
  )
}

function DialogBody({ entity, value, onChange, onClose, notice }: AdvancedFilterProps & { onClose: () => void; notice?: ReactNode }) {
  const fields = filterFields(entity)
  const scope = useFilterScope(entity)
  const sets = setChoices(useObjectSets(entity.id).data?.sets, entity.id)
  const [draft, setDraft] = useState<FilterGroup>(() => {
    if (value) return value
    const root = emptyGroup('and')
    const first = fields[0]
    if (first) root.children.push(newCondition(first))
    return root
  })
  const [checked, setChecked] = useState(false)
  const invalid = invalidConditions(draft, fields, scope)
  const shownInvalid = checked ? invalid : new Set<string>()
  const apply = () => {
    setChecked(true)
    if (invalid.size > 0 || !withinLimits(draft)) return
    onChange(compileFilter(draft, fields, scope) ? draft : null)
    onClose()
  }
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        apply()
      }}
    >
      {notice}
      <FilterBuilder value={draft} onChange={setDraft} fields={fields} scope={scope} invalid={shownInvalid} sets={sets} />
      {checked && invalid.size > 0 && (
        <Alert color="red" variant="light" mt="sm" data-testid="keel-filter-incomplete">
          {t('filter.incomplete')}
        </Alert>
      )}
      <Group justify="space-between" mt="md">
        <Button
          variant="subtle"
          color="gray"
          onClick={() => {
            onChange(null)
            onClose()
          }}
          data-testid="keel-filter-clear"
        >
          {t('filter.clear')}
        </Button>
        <Group gap="xs">
          <Button variant="default" onClick={onClose}>
            {t('common.cancel')}
          </Button>
          <Button type="submit" data-testid="keel-filter-apply">
            {t('common.apply')}
          </Button>
        </Group>
      </Group>
    </form>
  )
}
