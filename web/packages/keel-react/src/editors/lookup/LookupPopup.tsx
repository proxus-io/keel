import { Button, Group, Loader, Modal, ScrollArea, Table, Text, TextInput, UnstyledButton } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { IconArrowDown, IconArrowUp, IconPlus, IconSearch } from '@tabler/icons-react'
import { useState, type KeyboardEvent } from 'react'
import type { EntityMeta, Row, SortSpec } from '../../api/types'
import { t } from '../../i18n/i18n'
import { cellText, lookupColumns, lookupRequest, rowLabel, useLookupPages, type LookupSource } from './lookupData'

export interface LookupPopupProps {
  opened: boolean
  onClose: () => void
  /** The referenced entity. */
  target: EntityMeta
  /** The reference member's candidates (data source bound server-side); null = every readable target object. */
  source: LookupSource | null
  /** Called with the chosen row and its display text; the popup closes itself. */
  onSelect: (row: Row, label: string) => void
  /** Offers "New…" (quick-create) in the footer. */
  onCreate?: () => void
}

const PAGE = 50

/**
 * Grid popup of a lookup ("…" / F4): searchable (text columns), sortable (column headers, aria-sort), keyset paged ("Load more")
 * multi-column list of the candidates. Arrow keys move the active row; Enter or a double-click selects it.
 */
export function LookupPopup(props: LookupPopupProps) {
  return (
    <Modal
      opened={props.opened}
      onClose={props.onClose}
      title={t('lookup.popupTitle', { entity: props.target.caption })}
      size="xl"
      data-testid="keel-lookup-popup"
    >
      {props.opened && <PopupBody {...props} />}
    </Modal>
  )
}

function PopupBody({ target, source, onSelect, onClose, onCreate }: LookupPopupProps) {
  const columns = lookupColumns(target)
  const [search, setSearch] = useState('')
  const [debounced] = useDebouncedValue(search, 250)
  const [sort, setSort] = useState<SortSpec | null>(null)
  const [active, setActive] = useState(0)
  const pages = useLookupPages(target, source, lookupRequest(target, columns, debounced, sort, PAGE), true)
  const rows = pages.data?.pages.flatMap((p) => p.rows) ?? []
  const key = target.key
  const current = Math.min(active, Math.max(rows.length - 1, 0))

  const choose = (row: Row | undefined) => {
    if (!row) return
    onSelect(row, rowLabel(target, columns, row))
    onClose()
  }
  const toggleSort = (field: string) => {
    setSort((s) => (s?.field !== field ? { field } : s.desc ? null : { field, desc: true }))
    setActive(0)
  }
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === 'ArrowDown') setActive(Math.min(current + 1, rows.length - 1))
    else if (e.key === 'ArrowUp') setActive(Math.max(current - 1, 0))
    else if (e.key === 'Enter') choose(rows[current])
    else return
    e.preventDefault()
  }

  return (
    <div onKeyDown={onKeyDown}>
      <TextInput
        data-autofocus
        aria-label={t('lookup.search')}
        placeholder={t('lookup.search')}
        leftSection={<IconSearch size={14} />}
        rightSection={pages.isFetching ? <Loader size="xs" /> : null}
        value={search}
        onChange={(e) => {
          setSearch(e.currentTarget.value)
          setActive(0)
        }}
        data-testid="keel-lookup-popup-search"
        mb="xs"
      />
      <ScrollArea.Autosize mah="55vh" type="auto">
        <Table highlightOnHover striped stickyHeader aria-label={t('lookup.popupTitle', { entity: target.caption })} className="keel-lookup-table">
          <Table.Thead>
            <Table.Tr>
              {columns.map((c) => {
                const sorted = sort?.field === c.field ? (sort.desc ? 'descending' : 'ascending') : 'none'
                return (
                  <Table.Th key={c.id} aria-sort={sorted}>
                    {c.sortable ? (
                      <UnstyledButton
                        onClick={() => toggleSort(c.field)}
                        aria-label={t('lookup.sortBy', { caption: c.caption })}
                        fw={600}
                        fz="sm"
                        data-testid={`keel-lookup-popup-sort-${c.id}`}
                      >
                        <Group gap={4} wrap="nowrap">
                          {c.caption}
                          {sorted === 'ascending' && <IconArrowUp size={12} />}
                          {sorted === 'descending' && <IconArrowDown size={12} />}
                        </Group>
                      </UnstyledButton>
                    ) : (
                      c.caption
                    )}
                  </Table.Th>
                )
              })}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {rows.map((row, i) => (
              <Table.Tr
                key={key ? String(row[key]) : i}
                aria-selected={i === current}
                data-active={i === current || undefined}
                bg={i === current ? 'var(--mantine-primary-color-light)' : undefined}
                style={{ cursor: 'pointer' }}
                onClick={() => setActive(i)}
                onDoubleClick={() => choose(row)}
                data-testid="keel-lookup-popup-row"
              >
                {columns.map((c) => (
                  <Table.Td key={c.id}>{cellText(row, c)}</Table.Td>
                ))}
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
        {!pages.isFetching && rows.length === 0 && (
          <Text c="dimmed" fz="sm" ta="center" py="md">
            {t('lookup.noRows')}
          </Text>
        )}
      </ScrollArea.Autosize>
      <Group justify="space-between" mt="sm">
        <Text c="dimmed" fz="xs">
          {t('lookup.loaded', { count: rows.length })} · {t('lookup.hint')}
        </Text>
        <Group gap="xs">
          {onCreate && (
            <Button variant="default" size="xs" leftSection={<IconPlus size={14} />} onClick={onCreate} data-testid="keel-lookup-popup-new">
              {t('lookup.new', { entity: target.caption })}
            </Button>
          )}
          {pages.hasNextPage && (
            <Button
              variant="light"
              size="xs"
              loading={pages.isFetchingNextPage}
              onClick={() => void pages.fetchNextPage()}
              data-testid="keel-lookup-popup-more"
            >
              {t('lookup.loadMore')}
            </Button>
          )}
        </Group>
      </Group>
    </div>
  )
}
