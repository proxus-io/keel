import { Select } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState } from 'react'
import type { EditorProps } from '../registry/registry'
import { t } from '../i18n/i18n'
import { useUserRef, useUserSearch } from './hooks'
import { userDisplay } from './users'

/**
 * Editor of `[UserReference]` members (editor alias `user`): a searchable list of the tenant's active users
 * (`/api/users/lookup?search=`); the current value is shown by name (`?ids=`), also when that user is deactivated.
 */
export function UserEditor(p: EditorProps) {
  const value = typeof p.value === 'string' && p.value ? p.value : null
  const [search, setSearch] = useState('')
  const [opened, setOpened] = useState(false)
  const [debounced] = useDebouncedValue(search, 250)
  const current = useUserRef(value)
  const lookup = useUserSearch(debounced, opened && !p.readOnly)
  const currentItem = current.data
  const currentLabel = value ? userDisplay(value, currentItem) + (currentItem && !currentItem.active ? ` (${t('users.inactive')})` : '') : ''
  const data = (lookup.data?.items ?? []).map((u) => ({ value: u.id, label: userDisplay(u.id, u) }))
  if (value && !data.some((d) => d.value === value)) data.unshift({ value, label: currentLabel })
  return (
    <Select
      id={p.id}
      label={p.hideLabel ? undefined : p.label}
      aria-label={p.hideLabel ? p.label : undefined}
      placeholder={p.readOnly ? undefined : t('users.pick')}
      data={data}
      value={value}
      searchable={!p.readOnly}
      readOnly={p.readOnly}
      variant={p.readOnly ? 'filled' : 'default'}
      required={p.required && !p.readOnly}
      clearable={p.member.nullable && !p.readOnly}
      error={p.error}
      description={p.description}
      onBlur={p.onBlur}
      nothingFoundMessage={lookup.isFetching ? t('common.loadingEllipsis') : t('common.noMatches')}
      filter={({ options }) => options}
      searchValue={opened ? search : currentLabel}
      onSearchChange={(next) => {
        if (opened) setSearch(next)
      }}
      onDropdownOpen={() => {
        setOpened(true)
        setSearch('')
      }}
      onDropdownClose={() => setOpened(false)}
      onChange={(next) => p.onChange(next)}
      data-testid="keel-user-editor"
    />
  )
}
