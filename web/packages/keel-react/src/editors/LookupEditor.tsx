import { ActionIcon, Group, Select, Text, Tooltip, type ComboboxItem } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { IconDots, IconExternalLink, IconPlus } from '@tabler/icons-react'
import { Link } from '@tanstack/react-router'
import { useState, type ReactNode } from 'react'
import { useLookup, useMeta } from '../api/hooks'
import type { Row } from '../api/types'
import { t } from '../i18n/i18n'
import { findEntity } from '../model'
import type { EditorProps } from '../registry/registry'
import { paths } from '../shell/paths'
import { DependentLookupEditor } from './lookup/DependentLookup'
import { useEditorForm } from './lookup/formContext'
import { LookupPopup } from './lookup/LookupPopup'
import { cellText, DROPDOWN_COLUMNS, lookupColumns, lookupRequest, rowLabel, useLookupRows, type LookupSource } from './lookup/lookupData'
import { QuickCreateDialog } from './lookup/QuickCreateDialog'

export interface LookupSelectProps {
  /** Target entity id. */
  entityId: string
  value: string | null
  /** Display text of the current value when it is not among the loaded items (e.g. the row's "Category.Name"). */
  displayText?: string | null
  onChange: (id: string | null, display: string | null) => void
  id?: string
  label?: ReactNode
  placeholder?: string
  required?: boolean
  readOnly?: boolean
  clearable?: boolean
  error?: string
  description?: ReactNode
  onBlur?: () => void
  size?: 'xs' | 'sm' | 'md'
  /** Show a link to the referenced object's detail view. */
  withLink?: boolean
  'aria-label'?: string
  /** Render the dropdown in a portal (default). Use false inside popovers. */
  withinPortal?: boolean
  /** Tree entities: omit this node and its subtree (a node's parent picker). */
  excludeSubtree?: string | null
  /** Candidates of a reference member (its data source is bound server-side with these values) instead of every target object. */
  source?: LookupSource | null
  /** Offer the grid popup ("…" button, F4). */
  browse?: boolean
  /** Offer "New…" (quick-create) when the caller may create target objects. */
  allowCreate?: boolean
}

const NEW = '\u0000keel-new'

const text = (item: Row, field: string | null): string => {
  const v = field ? item[field] : undefined
  return v === null || v === undefined ? '' : String(v)
}

/**
 * Async, debounced reference combobox. Single-column targets search GET /data/{entity}/lookup; multi-column lookup views and
 * dependent references (`source`) query rows (POST /query or /candidates) and show up to three columns per option. Optionally a
 * grid popup ("…", F4) and quick-create ("New…" option and popup button).
 */
export function LookupSelect(props: LookupSelectProps) {
  const meta = useMeta()
  const target = findEntity(meta.data, props.entityId)
  const [search, setSearch] = useState('')
  const [opened, setOpened] = useState(false)
  const [popup, setPopup] = useState(false)
  const [creating, setCreating] = useState(false)
  const [debounced] = useDebouncedValue(search, 250)
  const [selected, setSelected] = useState<{ value: string; label: string } | null>(null)
  // The text of the current value (empty without one; the loaded display text only while it is still the loaded value).
  const currentLabel = !props.value ? '' : ((selected?.value === props.value ? selected.label : null) ?? props.displayText ?? props.value)
  // Opening the dropdown starts from the current text (focus returning from the popup keeps it visible); unchanged text searches nothing.
  const term = debounced === currentLabel ? '' : debounced
  const source = props.source ?? null
  const columns = target ? lookupColumns(target) : []
  const rowsMode = !props.excludeSubtree && (source !== null || columns.length > 1)
  const active = opened && !props.readOnly
  const lookup = useLookup(props.entityId, term, active && !rowsMode, props.excludeSubtree ?? null)
  const rows = useLookupRows(target, source, target ? lookupRequest(target, columns, term, null, 20) : {}, active && rowsMode)

  const keyField = target?.key ?? 'Id'
  const displayField = target?.display && target.members.some((m) => m.name === target.display && m.canRead) ? target.display : keyField
  const items = rowsMode ? (rows.data?.rows ?? []) : (lookup.data?.items ?? [])
  const byValue = new Map<string, Row>()
  const data: ComboboxItem[] = items.map((item) => {
    const value = text(item, keyField)
    byValue.set(value, item)
    return { value, label: rowsMode && target ? rowLabel(target, columns, item) : text(item, displayField) || value }
  })
  if (props.value && !data.some((d) => d.value === props.value)) data.unshift({ value: props.value, label: currentLabel })
  const canCreate = !!props.allowCreate && !props.readOnly && !!target?.operations.create
  if (canCreate && target) data.push({ value: NEW, label: t('lookup.new', { entity: target.caption }) })
  const fetching = rowsMode ? rows.isFetching : lookup.isFetching
  const shown = columns.slice(0, DROPDOWN_COLUMNS)
  const browse = !!props.browse && !props.readOnly && !!target

  const pick = (value: string | null, label: string | null) => {
    setSelected(value && label !== null ? { value, label } : null)
    props.onChange(value, label)
  }

  const select = (
    <Select
      id={props.id}
      label={props.label}
      aria-label={props['aria-label']}
      placeholder={props.placeholder ?? (props.readOnly ? undefined : t('common.search'))}
      data={data}
      value={props.value}
      searchable={!props.readOnly}
      readOnly={props.readOnly}
      variant={props.readOnly ? 'filled' : 'default'}
      required={props.required && !props.readOnly}
      clearable={props.clearable && !props.readOnly}
      error={props.error}
      description={props.description}
      size={props.size}
      onBlur={props.onBlur}
      nothingFoundMessage={fetching ? t('common.loadingEllipsis') : t('common.noMatches')}
      filter={({ options }) => options}
      comboboxProps={{ withinPortal: props.withinPortal ?? true }}
      searchValue={opened ? search : currentLabel}
      onSearchChange={(value) => {
        if (opened) setSearch(value)
      }}
      onDropdownOpen={() => {
        setOpened(true)
        setSearch(currentLabel)
      }}
      onDropdownClose={() => setOpened(false)}
      onKeyDown={(e) => {
        if (e.key !== 'F4' || !browse) return
        e.preventDefault()
        setPopup(true)
      }}
      renderOption={({ option }) => {
        if (option.value === NEW) {
          return (
            <Group gap={6} wrap="nowrap" c="var(--mantine-primary-color-filled)" data-testid="keel-lookup-new">
              <IconPlus size={14} />
              {option.label}
            </Group>
          )
        }
        const row = byValue.get(option.value)
        if (!row || shown.length < 2) return option.label
        return (
          <Group gap="md" wrap="nowrap" w="100%" className="keel-lookup-option">
            {shown.map((c, i) => (
              <Text key={c.id} fz="sm" c={i === 0 ? undefined : 'dimmed'} truncate style={{ flex: i === 0 ? 2 : 1, minWidth: 0 }}>
                {i === 0 ? option.label : cellText(row, c)}
              </Text>
            ))}
          </Group>
        )
      }}
      onChange={(value, option) => {
        if (value === NEW) {
          setCreating(true)
          return
        }
        pick(value, option?.label ?? null)
      }}
      style={{ flex: 1 }}
    />
  )
  const hasLink = !!props.withLink && !!props.value
  if (!hasLink && !browse && !canCreate) return select
  const iconSize = props.size === 'xs' ? 'md' : 'lg'
  const mb = props.error ? 22 : 1
  return (
    <Group gap={4} align="flex-end" wrap="nowrap">
      {select}
      {browse && target && (
        <Tooltip label={t('lookup.browse', { caption: target.caption })}>
          <ActionIcon
            variant="subtle"
            size={iconSize}
            mb={mb}
            onClick={() => setPopup(true)}
            aria-label={t('lookup.browse', { caption: target.caption })}
            data-testid="keel-lookup-browse"
          >
            <IconDots size={16} />
          </ActionIcon>
        </Tooltip>
      )}
      {hasLink && (
        <Tooltip label={t('detail.open', { caption: target?.caption ?? t('detail.openObject') })}>
          <ActionIcon
            component={Link}
            to={paths.detail(props.entityId, props.value!)}
            variant="subtle"
            size={iconSize}
            mb={mb}
            aria-label={t('detail.open', { caption: target?.caption ?? t('detail.openReferenced') })}
          >
            <IconExternalLink size={16} />
          </ActionIcon>
        </Tooltip>
      )}
      {browse && target && (
        <LookupPopup
          opened={popup}
          onClose={() => setPopup(false)}
          target={target}
          source={source}
          onSelect={(row, label) => pick(text(row, keyField), label)}
          onCreate={
            canCreate
              ? () => {
                  setPopup(false)
                  setCreating(true)
                }
              : undefined
          }
        />
      )}
      {canCreate && target && (
        <QuickCreateDialog
          opened={creating}
          onClose={() => setCreating(false)}
          entity={target}
          onCreated={(row) => pick(text(row, keyField), rowLabel(target, columns, row))}
        />
      )}
    </Group>
  )
}

/**
 * Editor for reference members (meta.reference): lookup combobox with the grid popup, quick-create and a link to the referenced detail
 * view. Members with a data source (meta `dataSource.dependsOn`) are dependent lookups: their candidates come from the server.
 */
export function LookupEditor(p: EditorProps) {
  const control = useEditorForm()
  if (!p.member.reference) return null
  if (p.member.dataSource) return <DependentLookupEditor {...p} control={control} />
  return <ReferenceLookup {...p} source={null} />
}

/** The reference combobox of an editor (shared by plain and dependent lookups). */
export function ReferenceLookup(p: EditorProps & { source: LookupSource | null; placeholder?: string; extraDescription?: ReactNode }) {
  const target = p.member.reference!
  // The loaded object's display text belongs to its loaded value only (not to a value changed or cleared since).
  const loaded = p.object?.[p.member.name] === p.value
  const display = p.member.lookupPath && loaded ? p.object?.[p.member.lookupPath] : undefined
  // A tree node's parent picker offers neither the node itself nor its descendants (the server would reject the cycle).
  const self = p.entity.key && p.entity.hierarchy?.parent === p.member.name ? p.object?.[p.entity.key] : undefined
  return (
    <LookupSelect
      entityId={target}
      id={p.id}
      label={p.hideLabel ? undefined : p.label}
      aria-label={p.hideLabel ? p.label : undefined}
      value={typeof p.value === 'string' && p.value ? p.value : null}
      displayText={typeof display === 'string' ? display : null}
      onChange={(id) => p.onChange(id)}
      onBlur={p.onBlur}
      required={p.required}
      readOnly={p.readOnly}
      clearable={p.member.nullable}
      error={p.error}
      description={p.extraDescription ?? p.description}
      placeholder={p.placeholder}
      withLink={!p.hideLabel}
      excludeSubtree={typeof self === 'string' && self ? self : null}
      source={p.source}
      browse
      allowCreate={!p.hideLabel}
    />
  )
}
