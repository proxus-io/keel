import { t, type EditorProps } from '@keel/react'
import { TextInput } from '@mantine/core'
import { IconBarcode } from '@tabler/icons-react'

const SKU = /^[A-Z0-9]+(?:-[A-Z0-9]+)*$/

/**
 * Custom editor registered for editorAlias "sku" (Product.Sku is declared with [Member(EditorAlias = "sku")]):
 * upper-cases input, uses a monospace font and hints at the expected shape. Validation of length/required still comes
 * from the meta-built zod schema.
 */
export function SkuEditor(p: EditorProps) {
  const value = typeof p.value === 'string' ? p.value : ''
  const hint = value && !SKU.test(value) ? t('sample.skuHint') : undefined
  return (
    <TextInput
      id={p.id}
      name={p.member.name}
      label={p.label}
      required={p.required && !p.readOnly}
      readOnly={p.readOnly}
      variant={p.readOnly ? 'filled' : 'default'}
      error={p.error}
      description={hint ?? t('sample.skuDescription')}
      maxLength={p.member.maxLength}
      styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }}
      leftSection={<IconBarcode size={16} aria-hidden />}
      value={value}
      onBlur={p.onBlur}
      onChange={(e) => p.onChange(e.currentTarget.value.toUpperCase())}
      data-editor="sku"
    />
  )
}
