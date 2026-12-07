// Pure layout helpers of the canvas: grid constants, react-grid-layout conversion, the stacked phone order, relative time tokens.

import type { DashboardSection, GridItem } from '../model/doc'

export const GRID_COLUMNS = 24
export const ROW_HEIGHT = 30
/** Below this canvas width widgets stack in one column (ordered by y, then x). */
export const STACK_BELOW = 768

export interface RglItem {
  i: string
  x: number
  y: number
  w: number
  h: number
  minW?: number
  minH?: number
}

/** Grid items as react-grid-layout items (clamped to the 24 columns, minimum 2×2). */
export const toRglLayout = (items: readonly GridItem[]): RglItem[] =>
  items.map((it) => {
    const w = Math.max(2, Math.min(GRID_COLUMNS, Math.round(it.w)))
    return { i: it.element, x: Math.max(0, Math.min(GRID_COLUMNS - w, Math.round(it.x))), y: Math.max(0, Math.round(it.y)), w, h: Math.max(2, Math.round(it.h)), minW: 2, minH: 2 }
  })

/** react-grid-layout items back to the document's grid items (in the given order). */
export const fromRglLayout = (layout: readonly { i: string; x: number; y: number; w: number; h: number }[]): GridItem[] =>
  layout.map((l) => ({ element: l.i, x: l.x, y: l.y, w: l.w, h: l.h }))

/** True when the layouts differ in any position or size (react-grid-layout reports unchanged layouts on mount). */
export const layoutChanged = (a: readonly GridItem[], b: readonly GridItem[]): boolean => {
  if (a.length !== b.length) return true
  const byId = new Map(a.map((i) => [i.element, i]))
  return b.some((i) => {
    const o = byId.get(i.element)
    return !o || o.x !== i.x || o.y !== i.y || o.w !== i.w || o.h !== i.h
  })
}

/** The phone order of a section: top to bottom, then left to right. */
export const stackedOrder = (items: readonly GridItem[]): GridItem[] => [...items].sort((a, b) => a.y - b.y || a.x - b.x)

/** Height (px) of a stacked widget on phones: its grid height, between 4 and 12 rows. */
export const stackedHeight = (item: GridItem): number => Math.max(4, Math.min(12, item.h)) * ROW_HEIGHT

/** The sections that render: untitled sections stay open, others follow their collapsed state. */
export const sectionOpen = (section: DashboardSection, toggled: ReadonlySet<string>): boolean => {
  const collapsed = !!section.collapsed && !!section.title
  return toggled.has(section.id) ? collapsed : !collapsed
}

const UNIT_MS: Record<string, number> = { s: 1e3, m: 60e3, h: 3600e3, d: 86400e3, w: 7 * 86400e3 }

/**
 * Client-side approximation of a range for display before the server answers (and for widgets without queries): "now",
 * "now-15m", "now-7d", ISO instants; months / years and period tokens ("today", "thisShift") fall back to the last 24 hours (the
 * server resolves them exactly).
 */
export const approxRange = (time: { from: string; to?: string }, now: number = Date.now()): { from: number; to: number } => {
  const point = (token: string | undefined, fallback: number): number => {
    if (!token || token === 'now') return now
    const rel = /^now-(\d+)([smhdwMy])$/.exec(token)
    if (rel) {
      const n = Number(rel[1])
      const unit = rel[2]!
      if (unit === 'M') return now - n * 30 * 86400e3
      if (unit === 'y') return now - n * 365 * 86400e3
      return now - n * UNIT_MS[unit]!
    }
    const iso = Date.parse(token)
    return Number.isNaN(iso) ? fallback : iso
  }
  const to = point(time.to, now)
  return { from: point(time.from, to - 86400e3), to }
}

/** True when the range moves with the clock (relative tokens): live windows slide. */
export const isRelativeRange = (time: { from: string; to?: string }): boolean =>
  !time.to || time.to === 'now' || !/^\d{4}-/.test(time.from)
