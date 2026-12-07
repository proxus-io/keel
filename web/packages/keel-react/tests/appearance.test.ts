import { describe, expect, it } from 'vitest'
import type { AppearanceRuleMeta, EntityMeta } from '../src/api/types'
import { toFormValues } from '../src/schema/formValues'
import { appearanceColor, appearanceFor, appearanceStyle, itemEffect } from '../src/views/appearance'
import { product } from './fixtures'

const discontinued = { field: 'Status', op: 'eq', value: 'Discontinued' } as const
const rules: AppearanceRuleMeta[] = [
  { id: 'P.Discontinued', criteria: discontinued, targets: ['*'], context: 'any', priority: 0, strike: true, fontColor: 'gray.6' },
  { id: 'P.Locked', criteria: discontinued, targets: ['Price', 'Stock'], context: 'detail', priority: 0, enabled: false },
  { id: 'P.LowStock', criteria: { field: 'Stock', op: 'lt', value: 10 }, targets: ['Stock'], context: 'any', priority: 0, backColor: 'red.1', bold: true },
  { id: 'P.Override', criteria: { field: 'Stock', op: 'lt', value: 10 }, targets: ['Stock'], context: 'any', priority: -1, backColor: 'blue.1' },
]
const entity: EntityMeta = { ...product, appearance: rules }
const values = (row: Record<string, unknown>) => toFormValues(entity.members, row)

describe('appearanceFor', () => {
  it('filters by context and criteria, merges by priority then declaration order (last wins per prop)', () => {
    const list = appearanceFor(entity, 'list', values({ Status: 2, Stock: 3 }))
    expect(list.row).toEqual({ strike: true, fontColor: 'gray.6' })
    expect(list.items.Price).toBeUndefined() // detail-only rule
    expect(list.items.Stock).toEqual({ backColor: 'red.1', bold: true }) // priority -1 applied first, then overridden
    const detail = appearanceFor(entity, 'detail', values({ Status: 2, Stock: 50 }))
    expect(detail.items.Price).toEqual({ enabled: false })
    expect(itemEffect(detail, 'Price')).toEqual({ strike: true, fontColor: 'gray.6', enabled: false })
    expect(appearanceFor(entity, 'detail', values({ Status: 1, Stock: 50 }))).toEqual({ row: {}, items: {} })
  })

  it('maps effects to styles and theme colors', () => {
    expect(appearanceColor('red.1')).toBe('var(--mantine-color-red-1)')
    expect(appearanceColor('#ff0000')).toBe('#ff0000')
    expect(appearanceColor('teal')).toBe('var(--mantine-color-teal-filled)')
    expect(appearanceStyle({ strike: true, bold: true, italic: true })).toEqual({ textDecoration: 'line-through', fontWeight: 700, fontStyle: 'italic' })
    expect(appearanceStyle({ visible: false })).toBeUndefined()
    // The theme-aware light variant brings its own text color unless a font color is set.
    expect(appearanceStyle({ backColor: 'red.light' })).toEqual({ backgroundColor: 'var(--mantine-color-red-light)', color: 'var(--mantine-color-red-light-color)' })
    expect(appearanceStyle({ backColor: 'red.light', fontColor: 'dark.9' })?.color).toBe('var(--mantine-color-dark-9)')
  })
})
