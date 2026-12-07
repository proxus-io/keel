import type { EditorProps } from '@keel/react'
import { Input, Rating } from '@mantine/core'

// #region demo:editor
/**
 * Editor for members declared with [Member(EditorAlias = "rating")] (Book.Rating): five stars instead of a number input.
 * Range validation (0..5) still comes from the metadata-built zod schema and from the server.
 */
export function RatingEditor(p: EditorProps) {
  const value = typeof p.value === 'number' ? p.value : 0
  return (
    <Input.Wrapper id={p.id} label={p.hideLabel ? undefined : p.label} error={p.error} required={p.required && !p.readOnly}>
      <Rating
        id={p.id}
        aria-label={p.label}
        value={value}
        readOnly={p.readOnly}
        onChange={(v) => p.onChange(v)}
        data-editor="rating"
        mt={4}
      />
    </Input.Wrapper>
  )
}
// #endregion
