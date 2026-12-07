import { Button, Group, Modal, MultiSelect, Stack, Text } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState } from 'react'
import { errorMessage } from '../../api/client'
import { useLookup } from '../../api/hooks'
import type { EntityMeta, Row } from '../../api/types'
import { t } from '../../i18n/i18n'

export interface LinkDialogProps {
  opened: boolean
  /** Caption of the collection (dialog title "Link <caption>"). */
  caption: string
  /** The many-to-many target entity (lookup source). */
  target: EntityMeta
  linking: boolean
  error?: unknown
  onClose: () => void
  /** Links the chosen targets; resolves true on success (the dialog then resets). */
  onLink: (ids: string[]) => Promise<boolean>
}

const text = (row: Row, field: string | null) => {
  const v = field ? row[field] : undefined
  return v === null || v === undefined ? '' : String(v)
}

/** Picks targets to link to a many-to-many collection: a searchable multi-select over GET /data/{target}/lookup. */
export function LinkDialog({ opened, caption, target, linking, error, onClose, onLink }: LinkDialogProps) {
  const [search, setSearch] = useState('')
  const [debounced] = useDebouncedValue(search, 250)
  const [selected, setSelected] = useState<string[]>([])
  // Labels of chosen items stay known when a later search no longer returns them.
  const [labels, setLabels] = useState<Record<string, string>>({})
  const lookup = useLookup(target.id, debounced, opened)
  const key = target.key ?? 'Id'
  const display = target.display && target.members.some((m) => m.name === target.display && m.canRead) ? target.display : key

  const items = (lookup.data?.items ?? []).map((row) => ({ value: text(row, key), label: text(row, display) || text(row, key) }))
  const data = [...items]
  for (const id of selected) if (!data.some((d) => d.value === id)) data.push({ value: id, label: labels[id] ?? id })

  const close = () => {
    setSelected([])
    setSearch('')
    onClose()
  }

  return (
    <Modal opened={opened} onClose={close} title={t('collection.linkTitle', { caption })} centered closeButtonProps={{ 'aria-label': t('common.close') }}>
      <Stack gap="md">
        <MultiSelect
          label={t('collection.toLink', { caption })}
          placeholder={selected.length === 0 ? t('common.search') : undefined}
          data={data}
          value={selected}
          searchable
          searchValue={search}
          onSearchChange={setSearch}
          filter={({ options }) => options}
          nothingFoundMessage={lookup.isFetching ? t('common.loadingEllipsis') : t('common.noMatches')}
          comboboxProps={{ withinPortal: true }}
          data-autofocus
          data-testid="keel-link-select"
          onChange={(ids) => {
            setLabels((prev) => {
              const next = { ...prev }
              for (const id of ids) next[id] ??= data.find((d) => d.value === id)?.label ?? id
              return next
            })
            setSelected(ids)
          }}
        />
        {error ? (
          <Text fz="sm" c="red" role="alert">
            {errorMessage(error)}
          </Text>
        ) : null}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" size="xs" onClick={close}>
            {t('common.cancel')}
          </Button>
          <Button size="xs" disabled={selected.length === 0} loading={linking} data-testid="keel-link-confirm"
            onClick={() =>
              void onLink(selected).then((ok) => {
                if (!ok) return
                setSelected([])
                setSearch('')
              })
            }>
            {t('collection.link')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}
