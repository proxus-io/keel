// Pure mutations of a dashboard document (the builder's undo history stores the results). Never mutate the input.

import { DASHBOARD_SCHEMA, type DashboardDoc, type DashboardSection, type DashboardWidget, type GridItem, type LocalText } from '../../model/doc'

export const GRID_COLUMNS = 24
const ID_PATTERN = /^[A-Za-z][A-Za-z0-9_-]{0,63}$/

/** A new, empty dashboard: last 6 hours, one untitled section. */
export const emptyDoc = (title: LocalText): DashboardDoc => ({
  schema: DASHBOARD_SCHEMA,
  title,
  time: { from: 'now-6h', to: 'now' },
  elements: {},
  layout: { kind: 'grid', sections: [{ id: 's1', items: [] }] },
})

/** A fresh id with `prefix` (letters/digits only) not used by `taken`. */
export const uniqueId = (taken: Iterable<string>, prefix: string): string => {
  const used = new Set(taken)
  const base = prefix.replace(/[^A-Za-z0-9]/g, '') || 'w'
  const clean = /^[A-Za-z]/.test(base) ? base.slice(0, 50) : `w${base.slice(0, 49)}`
  for (let n = 1; ; n++) {
    const id = `${clean}${n}`
    if (!used.has(id) && ID_PATTERN.test(id)) return id
  }
}

const overlaps = (a: Pick<GridItem, 'x' | 'y' | 'w' | 'h'>, b: Pick<GridItem, 'x' | 'y' | 'w' | 'h'>) =>
  a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h

/** Top-left-most free spot for a w×h item on the 24-column grid (rows grow downwards without limit). */
export const findFreeSpot = (items: readonly GridItem[], w: number, h: number): { x: number; y: number } => {
  const width = Math.min(Math.max(1, w), GRID_COLUMNS)
  const bottom = items.reduce((max, i) => Math.max(max, i.y + i.h), 0)
  for (let y = 0; y <= bottom; y++) {
    for (let x = 0; x + width <= GRID_COLUMNS; x++) {
      const candidate = { x, y, w: width, h }
      if (!items.some((i) => overlaps(i, candidate))) return { x, y }
    }
  }
  return { x: 0, y: bottom }
}

/** The section holding widget `id` (undefined when it is not placed). */
export const sectionOf = (doc: DashboardDoc, id: string): DashboardSection | undefined =>
  doc.layout.sections.find((s) => s.items.some((i) => i.element === id))

const mapSections = (doc: DashboardDoc, map: (s: DashboardSection) => DashboardSection): DashboardDoc => ({
  ...doc,
  layout: { ...doc.layout, sections: doc.layout.sections.map(map) },
})

/** Adds `widget` at the first free spot of `sectionId` (default: the first section; one is created when there is none). */
export const addWidget = (
  doc: DashboardDoc,
  widget: DashboardWidget,
  size: { w: number; h: number },
  sectionId?: string,
): { doc: DashboardDoc; id: string } => {
  const id = uniqueId(Object.keys(doc.elements), widget.type)
  const base = doc.layout.sections.length > 0 ? doc : { ...doc, layout: { ...doc.layout, sections: [{ id: 's1', items: [] }] } }
  const target = base.layout.sections.find((s) => s.id === sectionId) ?? base.layout.sections[0]!
  const w = Math.min(Math.max(1, size.w), GRID_COLUMNS)
  const spot = findFreeSpot(target.items, w, size.h)
  const next = mapSections(base, (s) => (s.id === target.id ? { ...s, collapsed: false, items: [...s.items, { element: id, ...spot, w, h: size.h }] } : s))
  return { doc: { ...next, elements: { ...next.elements, [id]: widget } }, id }
}

/** Removes widget `id` and its grid item. */
export const removeWidget = (doc: DashboardDoc, id: string): DashboardDoc => {
  const { [id]: _removed, ...elements } = doc.elements
  return { ...mapSections(doc, (s) => ({ ...s, items: s.items.filter((i) => i.element !== id) })), elements }
}

/** Copies widget `id` (same size) into the first free spot of its section. */
export const duplicateWidget = (doc: DashboardDoc, id: string): { doc: DashboardDoc; id: string } | null => {
  const widget = doc.elements[id]
  const section = sectionOf(doc, id)
  const item = section?.items.find((i) => i.element === id)
  if (!widget || !section || !item) return null
  return addWidget(doc, structuredClone(widget), { w: item.w, h: item.h }, section.id)
}

export const updateWidget = (doc: DashboardDoc, id: string, widget: DashboardWidget): DashboardDoc =>
  doc.elements[id] ? { ...doc, elements: { ...doc.elements, [id]: widget } } : doc

/** Moves widget `id` by (dx, dy) grid cells, clamped to the grid; overlapping is resolved by the canvas (vertical compaction). */
export const nudgeWidget = (doc: DashboardDoc, id: string, dx: number, dy: number): DashboardDoc =>
  mapSections(doc, (s) => ({
    ...s,
    items: s.items.map((i) =>
      i.element === id ? { ...i, x: Math.min(Math.max(0, i.x + dx), GRID_COLUMNS - i.w), y: Math.max(0, i.y + dy) } : i,
    ),
  }))

/** Replaces the grid items of a section (drag / resize result); unknown elements are dropped. */
export const setSectionItems = (doc: DashboardDoc, sectionId: string, items: readonly GridItem[]): DashboardDoc => {
  const current = doc.layout.sections.find((s) => s.id === sectionId)
  if (!current) return doc
  const clean = items
    .filter((i) => doc.elements[i.element])
    .map((i) => ({ element: i.element, x: i.x, y: i.y, w: i.w, h: i.h }))
  const same = clean.length === current.items.length &&
    clean.every((i) => current.items.some((c) => c.element === i.element && c.x === i.x && c.y === i.y && c.w === i.w && c.h === i.h))
  return same ? doc : mapSections(doc, (s) => (s.id === sectionId ? { ...s, items: clean } : s))
}

export const addSection = (doc: DashboardDoc, title: LocalText): { doc: DashboardDoc; id: string } => {
  const id = uniqueId(doc.layout.sections.map((s) => s.id), 's')
  return { doc: { ...doc, layout: { ...doc.layout, sections: [...doc.layout.sections, { id, title, items: [] }] } }, id }
}

/** Removes a section; its widgets move to the bottom of the previous (else the next) section. The last section cannot be removed. */
export const removeSection = (doc: DashboardDoc, sectionId: string): DashboardDoc => {
  const sections = doc.layout.sections
  const index = sections.findIndex((s) => s.id === sectionId)
  if (index < 0 || sections.length < 2) return doc
  const removed = sections[index]!
  const heirIndex = index > 0 ? index - 1 : 1
  const heir = sections[heirIndex]!
  const bottom = heir.items.reduce((max, i) => Math.max(max, i.y + i.h), 0)
  const top = removed.items.reduce((min, i) => Math.min(min, i.y), Number.POSITIVE_INFINITY)
  const moved = removed.items.map((i) => ({ ...i, y: bottom + i.y - (Number.isFinite(top) ? top : 0) }))
  const next = sections
    .map((s, i) => (i === heirIndex ? { ...s, items: [...s.items, ...moved] } : s))
    .filter((s) => s.id !== sectionId)
  return { ...doc, layout: { ...doc.layout, sections: next } }
}

export const updateSection = (doc: DashboardDoc, sectionId: string, patch: Partial<Pick<DashboardSection, 'title' | 'collapsed'>>): DashboardDoc =>
  mapSections(doc, (s) => (s.id === sectionId ? { ...s, ...patch } : s))

/** Moves a section up (-1) or down (+1). */
export const moveSection = (doc: DashboardDoc, sectionId: string, delta: -1 | 1): DashboardDoc => {
  const sections = [...doc.layout.sections]
  const index = sections.findIndex((s) => s.id === sectionId)
  const target = index + delta
  if (index < 0 || target < 0 || target >= sections.length) return doc
  ;[sections[index], sections[target]] = [sections[target]!, sections[index]!]
  return { ...doc, layout: { ...doc.layout, sections } }
}

/** Moves widget `id` to the first free spot of another section. */
export const moveWidgetToSection = (doc: DashboardDoc, id: string, sectionId: string): DashboardDoc => {
  const from = sectionOf(doc, id)
  const to = doc.layout.sections.find((s) => s.id === sectionId)
  const item = from?.items.find((i) => i.element === id)
  if (!from || !to || !item || from.id === to.id) return doc
  const spot = findFreeSpot(to.items, item.w, item.h)
  return mapSections(doc, (s) =>
    s.id === from.id ? { ...s, items: s.items.filter((i) => i.element !== id) } : s.id === to.id ? { ...s, items: [...s.items, { ...item, ...spot }] } : s,
  )
}
