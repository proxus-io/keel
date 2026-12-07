import {
  ActionIcon,
  Button,
  Checkbox,
  Group,
  NumberInput,
  Popover,
  SegmentedControl,
  Select,
  Stack,
  TextInput,
} from '@mantine/core'
import { DateInput } from '@mantine/dates'
import { IconFilter, IconFilterFilled } from '@tabler/icons-react'
import { useState } from 'react'
import { LookupSelect } from '../../editors/LookupEditor'
import { isNumeric, type ListColumn } from '../../model'
import { filterKindFor, type ColumnFilter } from './filterModel'
import { t } from '../../i18n/i18n'

export interface ColumnFilterControlProps {
  column: ListColumn
  value: ColumnFilter | undefined
  onChange: (filter: ColumnFilter | undefined) => void
}

const GUID = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/

/** Header filter button + popover editing one column filter (applied on "Apply" / Enter). */
export function ColumnFilterControl({ column, value, onChange }: ColumnFilterControlProps) {
  const kind = filterKindFor(column)
  const [opened, setOpened] = useState(false)
  const [draft, setDraft] = useState<ColumnFilter | undefined>(value)
  if (!kind) return null
  const active = !!value
  const apply = (next: ColumnFilter | undefined = draft) => {
    onChange(next)
    setOpened(false)
  }
  return (
    <Popover
      opened={opened}
      onChange={setOpened}
      position="bottom-start"
      shadow="md"
      trapFocus
      withinPortal
      onOpen={() => setDraft(value)}
    >
      <Popover.Target>
        <ActionIcon
          size="sm"
          variant={active ? 'light' : 'subtle'}
          color={active ? undefined : 'gray'}
          aria-label={t('list.filterColumn', { caption: column.caption })}
          aria-pressed={active}
          onClick={() => setOpened((o) => !o)}
        >
          {active ? <IconFilterFilled size={14} /> : <IconFilter size={14} />}
        </ActionIcon>
      </Popover.Target>
      <Popover.Dropdown miw={260}>
        <form
          onSubmit={(e) => {
            e.preventDefault()
            apply()
          }}
        >
          <Stack gap="xs">
            <FilterEditor column={column} kind={kind} draft={draft} setDraft={setDraft} />
            <Group justify="space-between" gap="xs">
              <Button size="xs" variant="subtle" color="gray" onClick={() => apply(undefined)}>
                {t('common.clear')}
              </Button>
              <Button size="xs" type="submit">
                {t('common.apply')}
              </Button>
            </Group>
          </Stack>
        </form>
      </Popover.Dropdown>
    </Popover>
  )
}

function FilterEditor({
  column,
  kind,
  draft,
  setDraft,
}: {
  column: ListColumn
  kind: ColumnFilter['kind']
  draft: ColumnFilter | undefined
  setDraft: (f: ColumnFilter | undefined) => void
}) {
  const label = column.caption
  switch (kind) {
    case 'text': {
      const f = draft?.kind === 'text' ? draft : { kind: 'text' as const, op: 'contains' as const, value: '' }
      return (
        <>
          <Select
            size="xs"
            label={t('list.operator')}
            data={[
              { value: 'contains', label: t('list.contains') },
              { value: 'startsWith', label: t('list.startsWith') },
              { value: 'eq', label: t('list.equals') },
            ]}
            value={f.op}
            allowDeselect={false}
            onChange={(op) => setDraft({ ...f, op: (op ?? 'contains') as typeof f.op })}
            comboboxProps={{ withinPortal: false }}
          />
          <TextInput size="xs" label={label} data-autofocus value={f.value} onChange={(e) => setDraft({ ...f, value: e.currentTarget.value })} />
        </>
      )
    }
    case 'range': {
      const f = draft?.kind === 'range' ? draft : { kind: 'range' as const }
      if (isNumeric(column.dataType)) {
        const num = (v: number | string) => (v === '' ? null : Number(v))
        return (
          <Group grow gap="xs">
            <NumberInput size="xs" label={t('common.from')} data-autofocus value={f.min ?? ''} onChange={(v) => setDraft({ ...f, min: num(v) })} />
            <NumberInput size="xs" label={t('common.to')} value={f.max ?? ''} onChange={(v) => setDraft({ ...f, max: num(v) })} />
          </Group>
        )
      }
      return (
        <Group grow gap="xs">
          <DateInput size="xs" label={t('common.from')} valueFormat="YYYY-MM-DD" clearable clearButtonProps={{ 'aria-label': t('list.clearFromDate') }} value={(f.min as string) ?? null} onChange={(v) => setDraft({ ...f, min: v })} popoverProps={{ withinPortal: false }} />
          <DateInput size="xs" label={t('common.to')} valueFormat="YYYY-MM-DD" clearable clearButtonProps={{ 'aria-label': t('list.clearToDate') }} value={(f.max as string) ?? null} onChange={(v) => setDraft({ ...f, max: v })} popoverProps={{ withinPortal: false }} />
        </Group>
      )
    }
    case 'in': {
      const f = draft?.kind === 'in' ? draft : { kind: 'in' as const, values: [] as number[] }
      return (
        <Checkbox.Group
          label={label}
          value={f.values.map(String)}
          onChange={(values) => setDraft(values.length ? { kind: 'in', values: values.map(Number) } : undefined)}
        >
          <Stack gap={6} mt={6}>
            {(column.member.enumValues ?? []).map((e) => (
              <Checkbox key={e.value} size="xs" value={String(e.value)} label={e.caption} />
            ))}
          </Stack>
        </Checkbox.Group>
      )
    }
    case 'bool': {
      // Nullable booleans: "(empty)" filters the unanswered rows (IS NULL), distinct from No.
      const current = draft?.kind === 'bool' ? (draft.value ? 'yes' : 'no') : draft?.kind === 'null' && draft.isNull ? 'empty' : 'any'
      return (
        <SegmentedControl
          size="xs"
          aria-label={label}
          data={[
            { value: 'any', label: t('common.any') },
            { value: 'yes', label: t('common.yes') },
            { value: 'no', label: t('common.no') },
            ...(column.member.nullable ? [{ value: 'empty', label: t('common.empty') }] : []),
          ]}
          value={current}
          onChange={(v) =>
            setDraft(v === 'any' ? undefined : v === 'empty' ? { kind: 'null', isNull: true } : { kind: 'bool', value: v === 'yes' })}
        />
      )
    }
    case 'ref': {
      const f = draft?.kind === 'ref' ? draft : undefined
      const target = column.member.reference
      if (target) {
        return (
          <LookupSelect
            entityId={target}
            label={label}
            size="xs"
            value={f?.id ?? null}
            displayText={f?.display ?? null}
            clearable
            withinPortal={false}
            onChange={(id, display) => setDraft(id ? { kind: 'ref', id, display: display ?? undefined } : undefined)}
          />
        )
      }
      const text = f?.id ?? ''
      return (
        <TextInput
          size="xs"
          label={t('list.idOf', { caption: label })}
          styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }}
          data-autofocus
          value={text}
          error={text && !GUID.test(text) ? t('list.fullIdentifier') : undefined}
          onChange={(e) => {
            const v = e.currentTarget.value.trim()
            setDraft(v ? { kind: 'ref', id: v } : undefined)
          }}
        />
      )
    }
    default:
      return null
  }
}

export const isValidFilter = (filter: ColumnFilter | undefined): boolean =>
  !filter || filter.kind !== 'ref' || GUID.test(filter.id)
