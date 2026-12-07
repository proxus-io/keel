import { MultiSelect } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { usersApi } from '../api/usersApi'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { useUserSearch } from '../users/hooks'

/** Names of the chosen recipients (one lookup by ids). */
function useNames(ids: readonly string[]): Map<string, string> {
  const { client } = useKeel()
  const key = [...ids].sort().join(',')
  const result = useQuery({
    queryKey: ['keel', 'schedules', 'recipients', key],
    queryFn: ({ signal }) => usersApi(client).lookup({ ids }, signal),
    enabled: ids.length > 0,
    staleTime: 300_000,
    retry: false,
  })
  return useMemo(() => new Map((result.data?.items ?? []).map((u) => [u.id, u.name ?? u.id])), [result.data])
}

/**
 * Other users of the tenant who also receive the schedule (active users by name, `/api/users/lookup`). Whether they may read the source
 * is checked by the server at every run (each recipient gets the report with their own permissions).
 */
export function RecipientsInput({ value, onChange, max, ownerId, disabled }: {
  value: string[]
  onChange: (ids: string[]) => void
  max: number
  ownerId?: string | null
  disabled?: boolean
}) {
  const [search, setSearch] = useState('')
  const [debounced] = useDebouncedValue(search, 250)
  const result = useUserSearch(debounced, !disabled)
  const [known, setKnown] = useState<Map<string, string>>(new Map())
  const loaded = useNames(value)
  const data = useMemo(() => {
    const options = new Map<string, string>()
    for (const id of value) options.set(id, known.get(id) ?? loaded.get(id) ?? id)
    for (const u of result.data?.items ?? []) if (u.id !== ownerId && u.active) options.set(u.id, u.name ?? u.id)
    return [...options].map(([v, label]) => ({ value: v, label }))
  }, [value, known, loaded, result.data, ownerId])
  return (
    <MultiSelect
      label={t('schedules.recipients')}
      description={t('schedules.recipientsHint')}
      placeholder={value.length === 0 ? t('schedules.recipientsPlaceholder') : undefined}
      data={data}
      value={value}
      onChange={(ids) => {
        const next = new Map(known)
        for (const d of data) next.set(d.value, d.label)
        setKnown(next)
        onChange(ids.slice(0, max))
      }}
      searchable
      searchValue={search}
      onSearchChange={setSearch}
      filter={({ options }) => options}
      maxValues={max}
      nothingFoundMessage={t('common.noMatches')}
      disabled={disabled}
      clearable
      data-testid="keel-schedule-recipients"
    />
  )
}
