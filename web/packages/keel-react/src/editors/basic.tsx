import { JsonInput, NumberInput, Select, Switch, TextInput, Textarea } from '@mantine/core'
import { DateInput } from '@mantine/dates'
import { useWatch, type Control } from 'react-hook-form'
import type { Row } from '../api/types'
import type { EditorProps } from '../registry/registry'
import type { FormValues } from '../schema/formValues'
import { useEditorForm } from './lookup/formContext'
import { numberSeparators } from '../format'
import { currentFormatLocale, t } from '../i18n/i18n'
import { SegmentedChoiceEditor } from './choice'
import { datePattern, numberInputFormat, numberStep, parseDateText } from './localeFormats'
import { ZonedDateTimePicker } from './ZonedDateTimePicker'

/** Props every built-in input editor shares (label, aria, required, read-only look, errors). */
export const editorInputProps = (p: EditorProps) => ({
  id: p.id,
  label: p.hideLabel ? undefined : p.label,
  'aria-label': p.hideLabel ? p.label : undefined,
  required: p.required && !p.readOnly,
  readOnly: p.readOnly,
  error: p.error,
  description: p.description,
  onBlur: p.onBlur,
  name: p.member.name,
  variant: p.readOnly ? ('filled' as const) : ('default' as const),
  // An [AutoNumber] member is empty until the server numbers it (on save, or on its transition).
  placeholder: p.member.autoNumber ? t('common.autoNumber') : undefined,
  'data-auto-number': p.member.autoNumber ? 'true' : undefined,
})

export function StringEditor(p: EditorProps) {
  const value = typeof p.value === 'string' ? p.value : ''
  const multiline = p.member.maxLength === undefined || p.member.maxLength > 250
  if (multiline) {
    return (
      <Textarea
        {...editorInputProps(p)}
        value={value}
        autosize
        minRows={1}
        maxRows={6}
        maxLength={p.member.maxLength}
        onChange={(e) => p.onChange(e.currentTarget.value)}
      />
    )
  }
  return (
    <TextInput {...editorInputProps(p)} value={value} maxLength={p.member.maxLength} onChange={(e) => p.onChange(e.currentTarget.value)} />
  )
}

/** Number input: locale separators, `format` (percent / currency) or `unit` as prefix / suffix, [Range] min / max; spin buttons on request. */
export function NumberField({ p, controls }: { p: EditorProps; controls: boolean }) {
  const control = useEditorForm()
  // A row currency ([Currency]) follows the form's current code; outside a form (grid cells) the row's.
  if (p.member.currencyMember && control) return <WatchedCurrencyField p={p} controls={controls} control={control} member={p.member.currencyMember} />
  return <NumberInputField p={p} controls={controls} row={p.object} />
}

function WatchedCurrencyField({ p, controls, control, member }: { p: EditorProps; controls: boolean; control: Control<FormValues>; member: string }) {
  const code = useWatch({ control, name: member }) as unknown
  return <NumberInputField p={p} controls={controls} row={{ [member]: code }} />
}

function NumberInputField({ p, controls, row }: { p: EditorProps; controls: boolean; row: Row | null | undefined }) {
  const { dataType, rangeMin, rangeMax } = p.member
  const integer = dataType === 'int32' || dataType === 'int64'
  const separators = numberSeparators()
  const display = numberInputFormat(p.member, currentFormatLocale(), row)
  return (
    <NumberInput
      {...editorInputProps(p)}
      value={typeof p.value === 'number' ? p.value : ''}
      allowDecimal={!integer}
      decimalScale={display.decimalScale}
      fixedDecimalScale={display.fixedDecimalScale}
      prefix={display.prefix}
      suffix={display.suffix}
      min={rangeMin}
      max={rangeMax}
      step={numberStep(p.member)}
      // No silent clamping on blur: an out-of-range value stays visible and the form reports the [Range] error.
      clampBehavior="none"
      thousandSeparator={separators.group}
      decimalSeparator={separators.decimal}
      hideControls={!controls || p.readOnly}
      data-format={p.member.format}
      data-currency={display.currency}
      onChange={(v) => p.onChange(v === '' || v === null ? null : Number(v))}
    />
  )
}

export function NumberEditor(p: EditorProps) {
  return <NumberField p={p} controls={false} />
}

/** Editor alias `spin`: the number input with increment / decrement buttons (arrow keys step either way). */
export function SpinNumberEditor(p: EditorProps) {
  return <NumberField p={p} controls />
}

/** Non-nullable booleans: a switch. Nullable booleans (`bool?`): Yes / No / (empty), so null stays distinguishable from false. */
export function BooleanEditor(p: EditorProps) {
  if (p.member.nullable) return <SegmentedChoiceEditor {...p} />
  return (
    <Switch
      id={p.id}
      label={p.hideLabel ? undefined : p.label}
      aria-label={p.hideLabel ? p.label : undefined}
      name={p.member.name}
      checked={p.value === true}
      disabled={p.readOnly}
      aria-readonly={p.readOnly || undefined}
      error={p.error}
      description={p.description}
      mt={p.hideLabel ? undefined : 'lg'}
      onChange={(e) => p.onChange(e.currentTarget.checked)}
    />
  )
}

export function GuidEditor(p: EditorProps) {
  return (
    <TextInput
      {...editorInputProps(p)}
      value={typeof p.value === 'string' ? p.value : ''}
      styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }}
      placeholder="00000000-0000-0000-0000-000000000000"
      onChange={(e) => p.onChange(e.currentTarget.value.trim() || null)}
    />
  )
}

export function EnumEditor(p: EditorProps) {
  const data = (p.member.enumValues ?? []).map((e) => ({ value: e.value, label: e.caption }))
  return (
    <Select<number>
      {...editorInputProps(p)}
      data={data}
      value={typeof p.value === 'number' ? p.value : null}
      clearable={p.member.nullable}
      allowDeselect={p.member.nullable}
      onChange={(v) => p.onChange(v)}
    />
  )
}

/** Calendar date in the formatting locale's numeric format ("15.03.2026" in tr-TR / de-DE), typed or picked; the value stays "YYYY-MM-DD". */
export function DateEditor(p: EditorProps) {
  const pattern = datePattern(currentFormatLocale())
  return (
    <DateInput
      {...editorInputProps(p)}
      value={typeof p.value === 'string' && p.value ? p.value : null}
      valueFormat={pattern}
      dateParser={(text) => parseDateText(text, pattern)}
      placeholder={p.member.autoNumber ? t('common.autoNumber') : pattern}
      clearable={p.member.nullable}
      clearButtonProps={{ 'aria-label': t('editor.clear', { caption: p.label }) }}
      onChange={(v) => p.onChange(v || null)}
    />
  )
}

/**
 * Date and time in the formatting locale's numeric format and clock, shown and typed in the VIEWER zone (`currentTimeZone()`, the same
 * zone the list shows), not the browser's; the value stays an ISO-8601 instant. DST gaps move forward, overlaps take the earlier time.
 */
export function DateTimeEditor(p: EditorProps) {
  return (
    <ZonedDateTimePicker
      {...editorInputProps(p)}
      instant={typeof p.value === 'string' && p.value ? p.value : null}
      clearable={p.member.nullable}
      clearButtonProps={{ 'aria-label': t('editor.clear', { caption: p.label }) }}
      onInstant={(ms) => p.onChange(ms === null ? null : new Date(ms).toISOString())}
    />
  )
}

export function JsonEditor(p: EditorProps) {
  return (
    <JsonInput
      {...editorInputProps(p)}
      value={typeof p.value === 'string' ? p.value : ''}
      formatOnBlur={!p.readOnly}
      autosize
      minRows={2}
      maxRows={10}
      validationError={undefined}
      onChange={(v) => p.onChange(v)}
    />
  )
}
