// Settings editors of the nine transformation kinds. Field pickers suggest the fields of the step's own input (so a field calculated by
// an earlier step is offered) and accept free text.

import { ActionIcon, Autocomplete, Button, Group, MultiSelect, NumberInput, SegmentedControl, Select, Stack, Switch, Text, TextInput } from '@mantine/core'
import { IconPlus, IconTrash } from '@tabler/icons-react'
import { t } from '../../../../i18n/i18n'
import type {
  CalculateFieldTransformation, FilterRowsTransformation, GroupByTransformation, JoinTransformation, LimitTransformation, PivotTransformation,
  ReduceTransformation, SortByTransformation, TransformAggregate, Transformation,
} from '../../../model/doc'
import { aggregateLabel, calcLabel, LIMIT_MAX, REDUCE_CALCS, TRANSFORM_AGGREGATES, type FieldChoice } from '../../model/transformations'
import { ExpressionInput } from '../ExpressionInput'
import { unitData } from '../FieldConfigTab'
import { clean, FieldInput, FieldsInput, RefSelect, type EditorProps } from './fieldInputs'
import { OrganizeEditor } from './OrganizeEditor'

const aggregateItems = () => TRANSFORM_AGGREGATES.map((fn) => ({ value: fn, label: aggregateLabel(fn) }))

export function KindEditor(props: EditorProps<Transformation>) {
  const v = props.value
  switch (v.kind) {
    case 'calculateField': return <CalculateFieldEditor {...props} value={v} />
    case 'filterRows': return <FilterRowsEditor {...props} value={v} />
    case 'organize': return <OrganizeEditor {...props} value={v} />
    case 'sortBy': return <SortByEditor {...props} value={v} />
    case 'limit': return <LimitEditor {...props} value={v} />
    case 'groupBy': return <GroupByEditor {...props} value={v} />
    case 'join': return <JoinEditor {...props} value={v} />
    case 'reduce': return <ReduceEditor {...props} value={v} />
    case 'pivot': return <PivotEditor {...props} value={v} />
  }
}

/** Row context of the checks: the known field names and labels (undefined without data, so unknown fields are not reported). */
const rowContext = (fields: readonly FieldChoice[], hasData: boolean) =>
  ({ kind: 'row' as const, fields: hasData ? [...new Set(fields.flatMap((f) => [f.value, f.label]))] : undefined })

function CalculateFieldEditor({ value, onChange, fields, refs, hasData }: EditorProps<CalculateFieldTransformation>) {
  return (
    <Stack gap="xs">
      <ExpressionInput value={value.expression} onChange={(expression) => onChange({ ...value, expression })} context={rowContext(fields, hasData)} fields={fields}
        label={t('dashbuild.expr.expression')} description={t('dashbuild.transform.calculateHint')} placeholder="Price * Quantity" multiline
        testId="keel-dashbuild-transform-expression" />
      <Group grow gap="xs">
        <TextInput size="xs" label={t('dashbuild.transform.alias')} value={value.alias} maxLength={64} error={value.alias.trim() ? undefined : t('dashbuild.transform.required')}
          onChange={(e) => onChange({ ...value, alias: e.currentTarget.value })} data-testid="keel-dashbuild-transform-alias" />
        <Autocomplete size="xs" label={t('dashbuild.field.unit')} data={unitData()} value={value.unit ?? ''} onChange={(unit) => onChange(clean({ ...value, unit: unit || undefined }))} />
      </Group>
      <Group grow gap="xs" align="flex-end">
        <RefSelect value={value.ref} refs={refs} onChange={(ref) => onChange(clean({ ...value, ref }))} />
        <Switch size="xs" label={t('dashbuild.transform.replace')} checked={!!value.replace} mb={6}
          onChange={(e) => onChange(clean({ ...value, replace: e.currentTarget.checked || undefined }))} />
      </Group>
    </Stack>
  )
}

function FilterRowsEditor({ value, onChange, fields, refs, hasData }: EditorProps<FilterRowsTransformation>) {
  return (
    <Stack gap="xs">
      <ExpressionInput value={value.expression} onChange={(expression) => onChange({ ...value, expression })} context={rowContext(fields, hasData)} fields={fields}
        label={t('dashbuild.transform.condition')} description={t('dashbuild.transform.filterHint')} placeholder="Value > 80" multiline
        testId="keel-dashbuild-transform-expression" />
      <RefSelect value={value.ref} refs={refs} onChange={(ref) => onChange(clean({ ...value, ref }))} />
    </Stack>
  )
}

function SortByEditor({ value, onChange, fields, refs }: EditorProps<SortByTransformation>) {
  return (
    <Stack gap="xs">
      <Group grow gap="xs" align="flex-end">
        <FieldInput label={t('dashbuild.transform.field')} value={value.field} fields={fields} onChange={(field) => onChange({ ...value, field })} testId="keel-dashbuild-transform-field" />
        <SegmentedControl size="xs" value={value.desc ? 'desc' : 'asc'} onChange={(d) => onChange(clean({ ...value, desc: d === 'desc' || undefined }))}
          data={[{ value: 'asc', label: t('dashbuild.transform.asc') }, { value: 'desc', label: t('dashbuild.transform.desc') }]} />
      </Group>
      <RefSelect value={value.ref} refs={refs} onChange={(ref) => onChange(clean({ ...value, ref }))} />
    </Stack>
  )
}

function LimitEditor({ value, onChange, refs }: EditorProps<LimitTransformation>) {
  return (
    <Group grow gap="xs">
      <NumberInput size="xs" label={t('dashbuild.transform.count')} min={1} max={LIMIT_MAX} allowDecimal={false} clampBehavior="strict" value={value.count}
        onChange={(n) => typeof n === 'number' && onChange({ ...value, count: Math.max(1, Math.min(LIMIT_MAX, Math.round(n))) })} data-testid="keel-dashbuild-transform-count" />
      <RefSelect value={value.ref} refs={refs} onChange={(ref) => onChange(clean({ ...value, ref }))} />
    </Group>
  )
}

function GroupByEditor({ value, onChange, fields, refs }: EditorProps<GroupByTransformation>) {
  const numbers = fields.filter((f) => f.type === 'number')
  const setAggregate = (i: number, patch: Partial<{ field: string; fn: TransformAggregate }>) =>
    onChange({ ...value, aggregates: value.aggregates.map((a, j) => (j === i ? { ...a, ...patch } : a)) })
  return (
    <Stack gap="xs">
      <FieldsInput label={t('dashbuild.transform.groupBy')} value={value.by} fields={fields} onChange={(by) => onChange({ ...value, by })} testId="keel-dashbuild-transform-by" />
      <Stack gap={4}>
        <Text fz="xs" fw={500}>{t('dashbuild.transform.aggregates')}</Text>
        {value.aggregates.map((a, i) => (
          <Group key={i} gap={4} wrap="nowrap" align="flex-end">
            <Select size="xs" w={120} data={aggregateItems()} value={a.fn} allowDeselect={false} aria-label={t('dashbuild.query.fn')}
              onChange={(fn) => fn && setAggregate(i, { fn: fn as TransformAggregate })} />
            <div style={{ flex: 1 }}>
              <FieldInput ariaLabel={t('dashbuild.query.field')} value={a.field} fields={fields} onChange={(field) => setAggregate(i, { field })} />
            </div>
            <ActionIcon variant="subtle" color="red" mb={2} onClick={() => onChange({ ...value, aggregates: value.aggregates.filter((_, j) => j !== i) })} aria-label={t('dashbuild.remove')}>
              <IconTrash size={14} />
            </ActionIcon>
          </Group>
        ))}
        <Button size="compact-xs" variant="subtle" leftSection={<IconPlus size={12} />} style={{ alignSelf: 'flex-start' }}
          onClick={() => onChange({ ...value, aggregates: [...value.aggregates, { field: numbers[0]?.value ?? '', fn: 'sum' }] })}>
          {t('dashbuild.query.addAggregate')}
        </Button>
      </Stack>
      <RefSelect value={value.ref} refs={refs} onChange={(ref) => onChange(clean({ ...value, ref }))} />
    </Stack>
  )
}

function JoinEditor({ value, onChange, fields }: EditorProps<JoinTransformation>) {
  return (
    <Group grow gap="xs" align="flex-end">
      <FieldInput label={t('dashbuild.transform.joinOn')} placeholder={t('dashbuild.transform.timeField')} value={value.on} fields={fields}
        onChange={(on) => onChange(clean({ ...value, on: on || undefined }))} testId="keel-dashbuild-transform-field" />
      <SegmentedControl size="xs" value={value.mode ?? 'outer'} onChange={(m) => onChange({ ...value, mode: m as 'inner' | 'outer' })}
        data={[{ value: 'outer', label: t('dashbuild.transform.joinOuter') }, { value: 'inner', label: t('dashbuild.transform.joinInner') }]} />
    </Group>
  )
}

function ReduceEditor({ value, onChange }: EditorProps<ReduceTransformation>) {
  return (
    <MultiSelect size="xs" label={t('dashbuild.transform.calcs')} data={REDUCE_CALCS.map((c) => ({ value: c, label: calcLabel(c) }))} value={value.calcs}
      maxValues={10} error={value.calcs.length ? undefined : t('dashbuild.transform.required')} onChange={(calcs) => onChange({ ...value, calcs })}
      data-testid="keel-dashbuild-transform-calcs" />
  )
}

function PivotEditor({ value, onChange, fields, refs }: EditorProps<PivotTransformation>) {
  return (
    <Stack gap="xs">
      <Group grow gap="xs">
        <FieldInput label={t('dashbuild.transform.pivotRow')} value={value.row} fields={fields} onChange={(row) => onChange({ ...value, row })} />
        <FieldInput label={t('dashbuild.transform.pivotColumn')} value={value.column} fields={fields} onChange={(column) => onChange({ ...value, column })} />
      </Group>
      <Group grow gap="xs">
        <FieldInput label={t('dashbuild.transform.pivotValue')} value={value.value} fields={fields} onChange={(v) => onChange({ ...value, value: v })} />
        <Select size="xs" label={t('dashbuild.query.fn')} data={aggregateItems()} value={value.fn ?? 'sum'} allowDeselect={false}
          onChange={(fn) => fn && onChange({ ...value, fn: fn as TransformAggregate })} />
      </Group>
      <RefSelect value={value.ref} refs={refs} onChange={(ref) => onChange(clean({ ...value, ref }))} />
    </Stack>
  )
}
