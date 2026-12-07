import { Button, Menu, Text } from '@mantine/core'
import { IconChevronDown, IconDeviceFloppy, IconSettings, IconStack2 } from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { useObjectSets } from '../api/objectSetsApi'
import type { Criteria } from '../api/criteriaTypes'
import type { EntityMeta } from '../api/types'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import type { FilterGroup } from '../views/list/filterBuilder/filterTree'
import { setChoices, withSet } from './objectSetModel'
import { SaveObjectSetDialog } from './SaveObjectSetDialog'
import { ObjectSetScheduleItems } from '../schedules/ObjectSetScheduleItems'

export interface ObjectSetMenuProps {
  entity: EntityMeta
  /** The advanced filter: applying a set adds an "In object set" condition to it (shown in the filter chip). */
  advanced: FilterGroup | null
  onAdvanced: (next: FilterGroup | null) => void
  /** The list's whole current filter (column filters, search, advanced filter): what "Save current filter" stores. */
  filter: Criteria | null
}

/** List toolbar menu "Object sets": apply a set of this entity as a filter condition, save the current filter as a set, manage sets. */
export function ObjectSetMenu({ entity, advanced, onAdvanced, filter }: ObjectSetMenuProps) {
  const { readOnly } = useKeel()
  const navigate = useNavigate()
  const [saving, setSaving] = useState(false)
  const list = useObjectSets(entity.id)
  const choices = setChoices(list.data?.sets, entity.id)
  const canShare = list.data?.canShare ?? false
  return (
    <>
      <Menu position="bottom-end" shadow="md" width={300}>
        <Menu.Target>
          <Button
            size="xs"
            variant="default"
            leftSection={<IconStack2 size={14} />}
            rightSection={<IconChevronDown size={12} />}
            data-testid="keel-object-set-menu"
          >
            {t('objectSets.menu')}
          </Button>
        </Menu.Target>
        <Menu.Dropdown data-testid="keel-object-set-dropdown">
          <Menu.Label>{t('objectSets.menu')}</Menu.Label>
          {choices.length === 0 ? (
            <Text c="dimmed" fz="xs" px="sm" py={4}>
              {t('objectSets.none', { entity: entity.caption })}
            </Text>
          ) : (
            choices.map((c) => (
              <Menu.Item
                key={c.name}
                onClick={() => onAdvanced(withSet(advanced, c))}
                aria-label={t('objectSets.apply', { caption: c.caption })}
                data-testid="keel-object-set-apply"
                data-set={c.name}
              >
                {c.caption}
              </Menu.Item>
            ))
          )}
          <Menu.Divider />
          <Menu.Item
            leftSection={<IconDeviceFloppy size={14} />}
            disabled={readOnly || !filter}
            title={filter ? undefined : t('objectSets.noFilter')}
            onClick={() => setSaving(true)}
            data-testid="keel-object-set-save-current"
          >
            {t('objectSets.saveCurrent')}
          </Menu.Item>
          <Menu.Item leftSection={<IconSettings size={14} />} onClick={() => void navigate({ to: paths.objectSets() })} data-testid="keel-object-set-manage">
            {t('objectSets.manage')}
          </Menu.Item>
          <ObjectSetScheduleItems entity={entity} choices={choices} />
        </Menu.Dropdown>
      </Menu>
      <SaveObjectSetDialog entity={entity} filter={filter} canShare={canShare} opened={saving} onClose={() => setSaving(false)} />
    </>
  )
}
