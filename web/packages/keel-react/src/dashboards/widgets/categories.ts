// Categorical shaping of group / row frames for bar and pie charts: categories × series matrix, top-N with "Others", sorting.

import { fieldLabel, frameLength, type FrameValue, type OkResult, seriesKey } from '../data/frames'
import type { FrameField } from '../model/wire'

export interface CategoryData {
  /** Category labels. */
  categories: string[]
  /** Raw category values (cross-filter / drill-down); null for "Others". */
  keys: FrameValue[]
  /** The field the categories came from. */
  categoryField?: FrameField
  /** One series per numeric field (and query). */
  series: { key: string; ref: string; field: FrameField; label: string; values: (number | null)[] }[]
}

/** Categories (first string / id field) × numeric fields of the frames; several queries add series over the union of categories. */
export const categoryData = (results: readonly OkResult[], emptyLabel: string): CategoryData => {
  const categories: string[] = []
  const keys: FrameValue[] = []
  const index = new Map<string, number>()
  let categoryField: FrameField | undefined
  const raw: { key: string; ref: string; field: FrameField; label: string; byCategory: Map<number, number | null> }[] = []
  for (const r of results) {
    const cat = r.frame.fields.find((f) => f.type === 'string') ?? r.frame.fields.find((f) => f.type === 'id')
    categoryField ??= cat
    const numeric = r.frame.fields.filter((f) => f.type === 'number')
    const n = frameLength(r.frame)
    const columns = numeric.map((f) => ({ key: seriesKey(r.ref, f), ref: r.ref, field: f, label: fieldLabel(f), byCategory: new Map<number, number | null>() }))
    for (let i = 0; i < n; i++) {
      const value = cat ? ((cat.values[i] ?? null) as FrameValue) : fieldLabel(numeric[0] ?? { name: '' })
      const label = value === null || value === '' ? emptyLabel : String(value)
      let at = index.get(label)
      if (at === undefined) {
        at = categories.length
        index.set(label, at)
        categories.push(label)
        keys.push(value)
      }
      for (const c of columns) {
        const v = c.field.values[i]
        c.byCategory.set(at, typeof v === 'number' ? v : null)
      }
    }
    raw.push(...columns)
  }
  return {
    categories,
    keys,
    categoryField,
    series: raw.map((c) => ({ key: c.key, ref: c.ref, field: c.field, label: c.label, values: categories.map((_, i) => c.byCategory.get(i) ?? null) })),
  }
}

const totals = (data: CategoryData): number[] => data.categories.map((_, i) => data.series.reduce((sum, s) => sum + (s.values[i] ?? 0), 0))

/** Sorted by the category total (asc / desc), or unchanged. */
export const sortCategories = (data: CategoryData, sort: 'none' | 'asc' | 'desc'): CategoryData => {
  if (sort === 'none') return data
  const sums = totals(data)
  const order = data.categories.map((_, i) => i).sort((a, b) => (sums[a]! - sums[b]!) * (sort === 'asc' ? 1 : -1))
  return {
    ...data,
    categories: order.map((i) => data.categories[i]!),
    keys: order.map((i) => data.keys[i] ?? null),
    series: data.series.map((s) => ({ ...s, values: order.map((i) => s.values[i] ?? null) })),
  }
}

/** The `top` largest categories (by total); the rest summed into one "Others" category (key null; `othersLabel` null: left out). `top` 0 = all. */
export const topCategories = (data: CategoryData, top: number, othersLabel: string | null): CategoryData => {
  if (top <= 0 || data.categories.length <= top) return data
  const sums = totals(data)
  const order = data.categories.map((_, i) => i).sort((a, b) => sums[b]! - sums[a]!)
  const keep = new Set(order.slice(0, top))
  const kept = data.categories.map((_, i) => i).filter((i) => keep.has(i))
  if (othersLabel === null) {
    return {
      ...data,
      categories: kept.map((i) => data.categories[i]!),
      keys: kept.map((i) => data.keys[i] ?? null),
      series: data.series.map((s) => ({ ...s, values: kept.map((i) => s.values[i] ?? null) })),
    }
  }
  return {
    ...data,
    categories: [...kept.map((i) => data.categories[i]!), othersLabel],
    keys: [...kept.map((i) => data.keys[i] ?? null), null],
    series: data.series.map((s) => ({
      ...s,
      values: [...kept.map((i) => s.values[i] ?? null), s.values.reduce<number>((sum, v, i) => (keep.has(i) ? sum : sum + (v ?? 0)), 0)],
    })),
  }
}
