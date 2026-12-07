import type { CellProps } from '@keel/react'
import { Rating } from '@mantine/core'

// #region demo:cell
/** List cell for members declared with [Member(EditorAlias = "rating")] (Book.Rating): read-only stars in grids and tree lists. */
export function RatingCell({ value, column }: CellProps) {
  if (typeof value !== 'number') return null
  return <Rating value={value} readOnly size="xs" aria-label={`${column.caption}: ${value}`} data-cell="rating" />
}
// #endregion
