import { ColorInput, Input, PasswordInput, Rating } from '@mantine/core'
import type { EditorProps } from '../registry/registry'
import { t } from '../i18n/i18n'

/**
 * Optional editors registered under aliases by `createDefaultRegistry` (`[Member(EditorAlias = "..")]`). Each keeps the wire value
 * of its data type; validation still comes from the metadata-built schema and the server.
 */

/** Alias `rating` (int members, typically `[Range(0, 5)]`): stars; the count is `rangeMax` (5 when absent, at most 10). */
export function RatingEditor(p: EditorProps) {
  const value = typeof p.value === 'number' ? p.value : 0
  const count = Math.min(10, Math.max(1, Math.trunc(p.member.rangeMax ?? 5)))
  return (
    <Input.Wrapper label={p.hideLabel ? undefined : p.label} error={p.error} description={p.description}
      required={p.required && !p.readOnly} labelElement="div">
      <Rating
        id={p.id}
        aria-label={p.label}
        name={p.member.name}
        count={count}
        value={value}
        readOnly={p.readOnly}
        onChange={(v) => {
          p.onChange(v)
          p.onBlur?.()
        }}
        data-editor="rating"
        mt={p.hideLabel ? undefined : 4}
      />
    </Input.Wrapper>
  )
}

const inputProps = (p: EditorProps) => ({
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
})

/** Alias `color` (string members): a hex color with swatch preview and picker; '' is no color. */
export function ColorEditor(p: EditorProps) {
  return (
    <ColorInput
      {...inputProps(p)}
      value={typeof p.value === 'string' ? p.value : ''}
      format="hex"
      disallowInput={p.readOnly}
      withPicker={!p.readOnly}
      withEyeDropper={!p.readOnly}
      eyeDropperButtonProps={{ 'aria-label': t('editor.eyeDropper') }}
      maxLength={p.member.maxLength}
      data-editor="color"
      onChange={(v) => p.onChange(v)}
    />
  )
}

/** Alias `password` (string members): masked input with a show / hide toggle. The value is still sent and stored as is. */
export function PasswordEditor(p: EditorProps) {
  return (
    <PasswordInput
      {...inputProps(p)}
      value={typeof p.value === 'string' ? p.value : ''}
      maxLength={p.member.maxLength}
      autoComplete="new-password"
      visibilityToggleButtonProps={{ 'aria-label': t('editor.passwordToggle', { caption: p.label }) }}
      data-editor="password"
      onChange={(e) => p.onChange(e.currentTarget.value)}
    />
  )
}
