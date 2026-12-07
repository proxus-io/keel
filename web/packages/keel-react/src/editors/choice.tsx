import { Group, Input, Radio, SegmentedControl } from '@mantine/core'
import type { MemberMeta } from '../api/types'
import type { EditorProps } from '../registry/registry'
import { t } from '../i18n/i18n'

/** One option of a choice editor; `value` is the option key ('' = null). */
export interface ChoiceOption {
  value: string
  label: string
}

/**
 * Options of an enum or boolean member: enum captions in declaration order, or Yes / No. Nullable members get a last
 * "(empty)" option, so null stays distinguishable from false / the first enum value.
 */
export const choiceOptions = (member: Pick<MemberMeta, 'dataType' | 'nullable' | 'enumValues'>): ChoiceOption[] => {
  const options: ChoiceOption[] = member.dataType === 'boolean'
    ? [{ value: 'true', label: t('common.yes') }, { value: 'false', label: t('common.no') }]
    : (member.enumValues ?? []).map((e) => ({ value: String(e.value), label: e.caption }))
  if (member.nullable) options.push({ value: '', label: t('common.empty') })
  return options
}

/** Option key of a form value (null → ''). */
export const choiceKey = (value: unknown): string => (value === null || value === undefined ? '' : String(value))

/** Form value of an option key: null, a boolean or an enum number. */
export const choiceValue = (member: Pick<MemberMeta, 'dataType'>, key: string): boolean | number | null => {
  if (key === '') return null
  if (member.dataType === 'boolean') return key === 'true'
  return Number(key)
}

const wrapperProps = (p: EditorProps) => ({
  label: p.hideLabel ? undefined : p.label,
  required: p.required && !p.readOnly,
  error: p.error,
  description: p.description,
  labelElement: 'div' as const,
})

/**
 * Editor alias `segmented` (and nullable booleans by default): a segmented control of the enum values or Yes / No (/ (empty)).
 * Suited to small enums (2–5 short captions).
 */
export function SegmentedChoiceEditor(p: EditorProps) {
  const options = choiceOptions(p.member)
  return (
    <Input.Wrapper {...wrapperProps(p)}>
      {/* A block row under the label (the label is inline-block and the control inline-flex: they would share a line). */}
      <div>
        <SegmentedControl
          id={p.id}
          name={p.member.name}
          data={options}
          value={choiceKey(p.value)}
          readOnly={p.readOnly}
          aria-label={p.label}
          aria-invalid={p.error ? true : undefined}
          data-editor="segmented"
          mt={p.hideLabel ? undefined : 4}
          onChange={(key) => {
            p.onChange(choiceValue(p.member, key))
            p.onBlur?.()
          }}
        />
      </div>
    </Input.Wrapper>
  )
}

/** Editor alias `radio`: a radio group of the enum values or Yes / No (/ (empty)), laid out in a row. */
export function RadioChoiceEditor(p: EditorProps) {
  const options = choiceOptions(p.member)
  return (
    <Radio.Group
      {...wrapperProps(p)}
      id={p.id}
      name={p.member.name}
      value={choiceKey(p.value)}
      readOnly={p.readOnly}
      aria-label={p.hideLabel ? p.label : undefined}
      data-editor="radio"
      onChange={(key) => {
        p.onChange(choiceValue(p.member, key))
        p.onBlur?.()
      }}
    >
      <Group gap="md" mt={p.hideLabel ? undefined : 4} wrap="wrap">
        {options.map((o) => (
          <Radio key={o.value} value={o.value} label={o.label} />
        ))}
      </Group>
    </Radio.Group>
  )
}
