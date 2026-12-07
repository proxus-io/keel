// Metadata pickers of the builder: entities, members, series, one object (lookup) and roles.

import { MultiSelect, Select, TagsInput, type ComboboxItem } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState } from 'react'
import { useLookup, useMeta } from '../../api/hooks'
import type { EntityMeta, MemberMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import { findEntity } from '../../model'
import { useMe } from '../../users/hooks'

const entityItems = (entities: readonly EntityMeta[]): ComboboxItem[] =>
  [...entities].sort((a, b) => a.caption.localeCompare(b.caption)).map((e) => ({ value: e.id, label: e.caption }))

export function EntitySelect({ entities, value, onChange, label, testId, clearable }: {
  entities: readonly EntityMeta[]
  value: string | undefined
  onChange: (id: string | undefined) => void
  label?: string
  testId?: string
  clearable?: boolean
}) {
  return (
    <Select
      size="xs"
      label={label ?? t('dashbuild.query.entity')}
      data={entityItems(entities)}
      value={value ?? null}
      onChange={(v) => onChange(v ?? undefined)}
      searchable
      clearable={clearable}
      nothingFoundMessage={t('dashbuild.nothingFound')}
      data-testid={testId}
    />
  )
}

const memberItems = (members: readonly MemberMeta[]): ComboboxItem[] => members.map((m) => ({ value: m.name, label: m.caption }))

export function MemberSelect({ members, value, onChange, label, clearable, testId }: {
  members: readonly MemberMeta[]
  value: string | undefined
  onChange: (name: string | undefined) => void
  label: string
  clearable?: boolean
  testId?: string
}) {
  return (
    <Select
      size="xs"
      label={label}
      data={memberItems(members)}
      value={value ?? null}
      onChange={(v) => onChange(v ?? undefined)}
      searchable
      clearable={clearable}
      nothingFoundMessage={t('dashbuild.nothingFound')}
      data-testid={testId}
    />
  )
}

export function MembersMultiSelect({ members, value, onChange, label }: {
  members: readonly MemberMeta[]
  value: readonly string[]
  onChange: (names: string[]) => void
  label: string
}) {
  return <MultiSelect size="xs" label={label} data={memberItems(members)} value={[...value]} onChange={onChange} searchable clearable />
}

/** The caller's readable members of an entity (not hidden or sensitive). */
export const pickableMembers = (entity: EntityMeta | undefined, filter: (m: MemberMeta) => boolean = () => true): MemberMeta[] =>
  (entity?.members ?? []).filter((m) => m.canRead && !m.hidden && !m.sensitive && filter(m)).sort((a, b) => a.order - b.order)

/** Searchable picker of one or more objects of an entity (lookup API, display member as label). */
export function ObjectPicker({ entityId, value, onChange, label, multiple }: {
  entityId: string
  value: readonly string[]
  onChange: (ids: string[]) => void
  label: string
  multiple?: boolean
}) {
  const entity = findEntity(useMeta().data, entityId)
  const [search, setSearch] = useState('')
  const [debounced] = useDebouncedValue(search, 250)
  const lookup = useLookup(entityId, debounced, !!entity)
  const keyName = entity?.key ?? 'id'
  const displayName = entity?.display ?? keyName
  const items: ComboboxItem[] = (lookup.data?.items ?? []).map((row) => ({ value: String(row[keyName]), label: String(row[displayName] ?? row[keyName]) }))
  for (const id of value) if (!items.some((i) => i.value === id)) items.push({ value: id, label: id })
  if (multiple) {
    return (
      <MultiSelect size="xs" label={label} data={items} value={[...value]} onChange={onChange} searchable searchValue={search}
        onSearchChange={setSearch} clearable filter={({ options }) => options} />
    )
  }
  return (
    <Select size="xs" label={label} data={items} value={value[0] ?? null} onChange={(v) => onChange(v ? [v] : [])} searchable
      searchValue={search} onSearchChange={setSearch} clearable filter={({ options }) => options} />
  )
}

/** Role names: free entry with the caller's own roles as suggestions. */
export function RolesInput({ value, onChange, label, disabled, testId }: {
  value: readonly string[]
  onChange: (roles: string[]) => void
  label: string
  disabled?: boolean
  testId?: string
}) {
  const me = useMe()
  const suggestions = (me.data?.roles ?? []).filter((r) => r.known).map((r) => r.name)
  return (
    <TagsInput size="xs" label={label} data={suggestions} value={[...value]} onChange={onChange} disabled={disabled} clearable
      placeholder={t('dashbuild.share.rolesPlaceholder')} data-testid={testId} />
  )
}
