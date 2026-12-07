import { ActionIcon, Group, MultiSelect, NumberInput, SegmentedControl, Select, TextInput, Tooltip } from '@mantine/core'
import { DateInput } from '@mantine/dates'
import { IconTrash } from '@tabler/icons-react'
import { allPeriods, datePeriods, maxPeriodDays, periodTakesDays, type DatePeriod, type MemberMeta } from '../../../api/types'
import { LookupSelect } from '../../../editors/LookupEditor'
import { t } from '../../../i18n/i18n'
import { isNumeric } from '../../../model'
import { newCondition, operatorsFor, periodLabel, type FilterCondition, type FilterOp, type FilterValue } from './filterTree'

export interface ConditionRowProps {
  condition: FilterCondition
  fields: readonly MemberMeta[]
  invalid: boolean
  onChange: (next: FilterCondition) => void
  onRemove: () => void
  /** The entity has a business zone: shift and production-day periods are offered too. */
  business?: boolean
}

/** One condition of the advanced filter: field, operator (by data type) and a value editor matching the field. */
export function ConditionRow({ condition, fields, invalid, onChange, onRemove, business = false }: ConditionRowProps) {
  const member = fields.find((m) => m.name === condition.field)
  const ops = member ? operatorsFor(member) : []
  return (
    <Group gap="xs" wrap="nowrap" align="flex-start" data-testid="keel-filter-condition" data-invalid={invalid || undefined}>
      <Select
        size="xs"
        w={180}
        aria-label={t('filter.field')}
        searchable
        allowDeselect={false}
        data={fields.map((m) => ({ value: m.name, label: m.caption }))}
        value={member ? member.name : null}
        error={!member && invalid}
        onChange={(name) => {
          const next = fields.find((m) => m.name === name)
          if (next) onChange({ ...newCondition(next), id: condition.id })
        }}
        comboboxProps={{ withinPortal: true }}
        data-testid="keel-filter-field"
      />
      <Select
        size="xs"
        w={170}
        aria-label={t('filter.operator')}
        allowDeselect={false}
        data={ops.map((op) => ({ value: op, label: t(`filter.op.${op}`) }))}
        value={ops.includes(condition.op) ? condition.op : null}
        onChange={(op) => {
          if (!op) return
          const keep = sameValueKind(condition.op, op as FilterOp)
          const fresh = op === 'inPeriod' ? { value: 'thisWeek' } : {}
          onChange({ kind: 'condition', id: condition.id, field: condition.field, op: op as FilterOp, ...(keep ? valuesOf(condition) : fresh) })
        }}
        comboboxProps={{ withinPortal: true }}
        data-testid="keel-filter-operator"
      />
      {member && <ValueEditor member={member} condition={condition} invalid={invalid} onChange={onChange} business={business} />}
      <Tooltip label={t('filter.remove')}>
        <ActionIcon variant="subtle" color="gray" onClick={onRemove} aria-label={t('filter.remove')} data-testid="keel-filter-remove">
          <IconTrash size={14} />
        </ActionIcon>
      </Tooltip>
    </Group>
  )
}

const kindOf = (op: FilterOp) =>
  op === 'isNull' || op === 'isNotNull' ? 'none'
    : op === 'in' || op === 'notIn' ? 'list'
      : op === 'between' ? 'range'
        : op === 'inPeriod' ? 'period' : 'single'

const sameValueKind = (a: FilterOp, b: FilterOp) => {
  const ka = kindOf(a)
  const kb = kindOf(b)
  return ka === kb || (ka === 'single' && kb === 'range') || (ka === 'range' && kb === 'single')
}

const valuesOf = (c: FilterCondition): Partial<FilterCondition> => ({
  ...(c.value !== undefined ? { value: c.value } : {}),
  ...(c.valueTo !== undefined ? { valueTo: c.valueTo } : {}),
  ...(c.values ? { values: c.values } : {}),
  ...(c.display ? { display: c.display } : {}),
  ...(c.days !== undefined ? { days: c.days } : {}),
})

function ValueEditor({ member, condition, invalid, onChange, business }: { member: MemberMeta; condition: FilterCondition; invalid: boolean; onChange: (c: FilterCondition) => void; business: boolean }) {
  const kind = kindOf(condition.op)
  if (kind === 'none') return null
  const error = invalid
  if (kind === 'period') return <PeriodEditor condition={condition} invalid={invalid} onChange={onChange} business={business} />
  if (kind === 'list') {
    return (
      <MultiSelect
        size="xs"
        miw={200}
        style={{ flex: 1 }}
        aria-label={t('filter.value')}
        data={(member.enumValues ?? []).map((e) => ({ value: String(e.value), label: e.caption }))}
        value={(condition.values ?? []).map(String)}
        onChange={(values) => onChange({ ...condition, values: values.map(Number) })}
        error={error && (condition.values?.length ?? 0) === 0}
        comboboxProps={{ withinPortal: true }}
        data-testid="keel-filter-value"
      />
    )
  }
  const single = (value: FilterValue | undefined, set: (v: FilterValue) => void, label: string, testId: string) => (
    <Scalar member={member} condition={condition} value={value} set={set} label={label} error={error && (value === undefined || value === null || value === '')} testId={testId} onChange={onChange} />
  )
  if (kind === 'range') {
    return (
      <Group gap={6} wrap="nowrap" style={{ flex: 1 }}>
        {single(condition.value, (v) => onChange({ ...condition, value: v }), t('filter.value'), 'keel-filter-value')}
        {single(condition.valueTo, (v) => onChange({ ...condition, valueTo: v }), t('filter.valueTo'), 'keel-filter-value-to')}
      </Group>
    )
  }
  return single(condition.value, (v) => onChange({ ...condition, value: v }), t('filter.value'), 'keel-filter-value')
}

/**
 * Relative period of a date member: the token, plus the number of days of lastNDays / nextNDays (kept as tokens when saved). Entities with
 * a business zone also get shift and production-day periods (a saved one stays selectable even where it is no longer offered).
 */
function PeriodEditor({ condition, invalid, onChange, business }: { condition: FilterCondition; invalid: boolean; onChange: (c: FilterCondition) => void; business: boolean }) {
  const period = allPeriods.find((p) => p === condition.value) ?? null
  const offered: readonly DatePeriod[] = business || (period && !datePeriods.some((p) => p === period)) ? allPeriods : datePeriods
  return (
    <Group gap={6} wrap="nowrap" style={{ flex: 1 }}>
      <Select
        size="xs"
        miw={170}
        aria-label={t('filter.period.label')}
        allowDeselect={false}
        data={offered.map((p) => ({ value: p, label: periodLabel(p, periodTakesDays(p) ? (condition.days ?? 7) : undefined) }))}
        value={period}
        error={invalid && !period}
        onChange={(v) => {
          const next = offered.find((p) => p === v)
          if (!next) return
          const { days: _days, ...rest } = condition
          onChange(periodTakesDays(next) ? { ...rest, value: next, days: condition.days ?? 7 } : { ...rest, value: next })
        }}
        comboboxProps={{ withinPortal: true }}
        data-testid="keel-filter-period"
      />
      {period && periodTakesDays(period) && (
        <NumberInput
          size="xs"
          w={90}
          aria-label={t('filter.period.days')}
          min={1}
          max={maxPeriodDays}
          allowDecimal={false}
          value={condition.days ?? ''}
          onChange={(v) => onChange({ ...condition, days: v === '' ? undefined : Number(v) })}
          error={invalid}
          data-testid="keel-filter-period-days"
        />
      )}
    </Group>
  )
}

interface ScalarProps {
  member: MemberMeta
  condition: FilterCondition
  value: FilterValue | undefined
  set: (v: FilterValue) => void
  label: string
  error: boolean
  testId: string
  onChange: (c: FilterCondition) => void
}

function Scalar({ member, condition, value, set, label, error, testId, onChange }: ScalarProps) {
  if (member.reference) {
    return (
      <div style={{ flex: 1, minWidth: 200 }}>
        <LookupSelect
          entityId={member.reference}
          aria-label={label}
          size="xs"
          value={typeof value === 'string' && value ? value : null}
          displayText={condition.display ?? null}
          error={error ? ' ' : undefined}
          onChange={(id, display) => onChange({ ...condition, value: id, ...(display ? { display } : { display: undefined }) })}
        />
      </div>
    )
  }
  if (member.dataType === 'boolean') {
    return (
      <SegmentedControl
        size="xs"
        aria-label={label}
        data={[
          { value: 'yes', label: t('common.yes') },
          { value: 'no', label: t('common.no') },
        ]}
        value={value === false ? 'no' : 'yes'}
        onChange={(v) => set(v === 'yes')}
        data-testid={testId}
      />
    )
  }
  if (member.dataType === 'date' || member.dataType === 'dateTime') {
    return (
      <DateInput
        size="xs"
        miw={140}
        style={{ flex: 1 }}
        aria-label={label}
        valueFormat="YYYY-MM-DD"
        value={typeof value === 'string' ? value : null}
        onChange={(v) => set(v)}
        error={error}
        popoverProps={{ withinPortal: true }}
        data-testid={testId}
      />
    )
  }
  if (isNumeric(member.dataType)) {
    return (
      <NumberInput
        size="xs"
        miw={120}
        style={{ flex: 1 }}
        aria-label={label}
        value={typeof value === 'number' ? value : ''}
        onChange={(v) => set(v === '' ? null : Number(v))}
        allowDecimal={member.dataType === 'decimal' || member.dataType === 'double'}
        error={error}
        data-testid={testId}
      />
    )
  }
  return (
    <TextInput
      size="xs"
      miw={160}
      style={{ flex: 1 }}
      aria-label={label}
      value={typeof value === 'string' ? value : ''}
      onChange={(e) => set(e.currentTarget.value)}
      error={error}
      data-testid={testId}
    />
  )
}
