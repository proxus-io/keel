// Field pickers of the transformation editors: suggestions from the step's input frames, free text for fields that do not exist yet
// (no preview data, or created by a later change), and the query (ref) select.

import { Autocomplete, Group, Select, TagsInput, Text } from '@mantine/core'
import { t } from '../../../../i18n/i18n'
import type { Transformation } from '../../../model/doc'
import type { FieldChoice } from '../../model/transformations'

const ALL = '*'

export interface EditorProps<T extends Transformation> {
  value: T
  onChange: (next: Transformation) => void
  fields: readonly FieldChoice[]
  refs: readonly string[]
  hasData: boolean
}

/** Drops keys set to undefined (optional settings are omitted in the document). */
export const clean = <T extends object>(value: T): T =>
  Object.fromEntries(Object.entries(value).filter(([, v]) => v !== undefined)) as T

const unique = (fields: readonly FieldChoice[]) => [...new Set(fields.map((f) => f.value))]

function FieldOption({ value, fields }: { value: string; fields: readonly FieldChoice[] }) {
  const f = fields.find((x) => x.value === value)
  return (
    <Group gap={6} wrap="nowrap" justify="space-between" w="100%">
      <Text fz="xs" ff="monospace" truncate="end">{value}</Text>
      <Group gap={6} wrap="nowrap">
        {f && f.label !== f.value ? <Text fz={11} c="dimmed" truncate="end" maw={140}>{f.label}</Text> : null}
        {f ? <Text fz={10} c="dimmed" tt="uppercase">{f.type}</Text> : null}
      </Group>
    </Group>
  )
}

export function FieldInput({ value, onChange, fields, label, ariaLabel, placeholder, testId }: {
  value: string | undefined
  onChange: (field: string) => void
  fields: readonly FieldChoice[]
  label?: string
  /** Accessible name when there is no visible label. */
  ariaLabel?: string
  placeholder?: string
  testId?: string
}) {
  return (
    <Autocomplete size="xs" label={label} aria-label={label ? undefined : ariaLabel} placeholder={placeholder ?? t('dashbuild.transform.fieldPlaceholder')} data={unique(fields)} value={value ?? ''}
      onChange={onChange} renderOption={({ option }) => <FieldOption value={option.value} fields={fields} />} maxDropdownHeight={240} data-testid={testId} />
  )
}

export function FieldsInput({ value, onChange, fields, label, testId }: {
  value: readonly string[]
  onChange: (fields: string[]) => void
  fields: readonly FieldChoice[]
  label: string
  testId?: string
}) {
  return (
    <TagsInput size="xs" label={label} placeholder={value.length ? undefined : t('dashbuild.transform.fieldPlaceholder')} data={unique(fields)} value={[...value]}
      onChange={onChange} renderOption={({ option }) => <FieldOption value={option.value} fields={fields} />} maxDropdownHeight={240} clearable data-testid={testId} />
  )
}

/** All queries, or one query's frame. */
export function RefSelect({ value, onChange, refs }: { value: string | undefined; onChange: (ref: string | undefined) => void; refs: readonly string[] }) {
  const options = value && !refs.includes(value) ? [...refs, value] : refs
  return (
    <Select size="xs" label={t('dashbuild.transform.ref')} value={value ?? ALL} allowDeselect={false}
      data={[{ value: ALL, label: t('dashbuild.transform.allQueries') }, ...options.map((r) => ({ value: r, label: t('dashbuild.transform.onlyQuery', { ref: r }) }))]}
      onChange={(r) => onChange(!r || r === ALL ? undefined : r)} data-testid="keel-dashbuild-transform-ref" />
  )
}
