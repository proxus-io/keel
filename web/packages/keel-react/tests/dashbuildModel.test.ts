import { describe, expect, it } from 'vitest'
import { DASHBOARD_SCHEMA, type DashboardDoc } from '../src/dashboards/model/doc'
import {
  addSection, addWidget, duplicateWidget, emptyDoc, findFreeSpot, moveSection, moveWidgetToSection, nudgeWidget, removeSection, removeWidget,
  sectionOf, setSectionItems, uniqueId,
} from '../src/dashboards/builder/model/docOps'
import { canRedo, canUndo, COALESCE_MS, HISTORY_LIMIT, historyReducer, initialHistory } from '../src/dashboards/builder/model/history'
import { localText, setLocalText } from '../src/dashboards/builder/model/localText'
import { parseDoc, validateDoc } from '../src/dashboards/builder/model/validate'
import { joinCriteria, nextRef, sortThresholds, splitCriteria } from '../src/dashboards/builder/model/queryModel'
import { isDashboardConflict } from '../src/dashboards/api/dashboardsApi'
import { KeelApiError } from '../src/api/client'

const stat = { type: 'stat' as const }

describe('dashboard doc mutations', () => {
  it('adds widgets at the first free spot, left to right then down', () => {
    let doc = emptyDoc('T')
    const a = addWidget(doc, stat, { w: 12, h: 4 })
    const b = addWidget(a.doc, stat, { w: 12, h: 4 })
    const c = addWidget(b.doc, stat, { w: 6, h: 4 })
    doc = c.doc
    const items = doc.layout.sections[0]!.items
    expect(items.map((i) => [i.x, i.y])).toEqual([[0, 0], [12, 0], [0, 4]])
    expect(new Set([a.id, b.id, c.id]).size).toBe(3)
    expect(Object.keys(doc.elements)).toHaveLength(3)
  })
  it('finds free spots and clamps widths to the grid', () => {
    expect(findFreeSpot([{ element: 'a', x: 0, y: 0, w: 24, h: 2 }], 40, 2)).toEqual({ x: 0, y: 2 })
    expect(findFreeSpot([], 6, 3)).toEqual({ x: 0, y: 0 })
  })
  it('creates ids that match the id pattern and avoid collisions', () => {
    expect(uniqueId(['stat1'], 'stat')).toBe('stat2')
    expect(uniqueId([], '9-x')).toMatch(/^[A-Za-z][A-Za-z0-9_-]*$/)
  })
  it('removes and duplicates widgets without touching the input', () => {
    const { doc, id } = addWidget(emptyDoc('T'), { type: 'gauge', title: 'G' }, { w: 6, h: 6 })
    const copy = duplicateWidget(doc, id)!
    expect(copy.doc.elements[copy.id]).toEqual({ type: 'gauge', title: 'G' })
    expect(copy.doc.elements[copy.id]).not.toBe(doc.elements[id])
    const removed = removeWidget(copy.doc, id)
    expect(removed.elements[id]).toBeUndefined()
    expect(sectionOf(removed, id)).toBeUndefined()
    expect(doc.elements[id]).toBeDefined()
  })
  it('nudges within the grid', () => {
    const { doc, id } = addWidget(emptyDoc('T'), stat, { w: 6, h: 4 })
    expect(nudgeWidget(doc, id, -3, -1).layout.sections[0]!.items[0]).toMatchObject({ x: 0, y: 0 })
    expect(nudgeWidget(doc, id, 30, 2).layout.sections[0]!.items[0]).toMatchObject({ x: 18, y: 2 })
  })
  it('keeps the same document when the grid reports an unchanged layout', () => {
    const { doc } = addWidget(emptyDoc('T'), stat, { w: 6, h: 4 })
    const items = doc.layout.sections[0]!.items
    expect(setSectionItems(doc, 's1', items.map((i) => ({ ...i })))).toBe(doc)
    expect(setSectionItems(doc, 's1', items.map((i) => ({ ...i, y: 3 }))).layout.sections[0]!.items[0]!.y).toBe(3)
  })
  it('adds, moves and removes sections; removed widgets move to the previous section', () => {
    const a = addWidget(emptyDoc('T'), stat, { w: 6, h: 4 })
    const s = addSection(a.doc, 'Second')
    const b = addWidget(s.doc, stat, { w: 6, h: 4 }, s.id)
    expect(sectionOf(b.doc, b.id)!.id).toBe(s.id)
    expect(moveSection(b.doc, s.id, -1).layout.sections[0]!.id).toBe(s.id)
    const removed = removeSection(b.doc, s.id)
    expect(removed.layout.sections).toHaveLength(1)
    expect(removed.layout.sections[0]!.items.find((i) => i.element === b.id)).toMatchObject({ y: 4 })
    expect(removeSection(removed, 's1')).toBe(removed)
    const moved = moveWidgetToSection(b.doc, a.id, s.id)
    expect(sectionOf(moved, a.id)!.id).toBe(s.id)
  })
})

describe('undo / redo history', () => {
  const d = (title: string): DashboardDoc => emptyDoc(title)
  it('undoes and redoes; a new change clears redo', () => {
    let h = initialHistory(d('0'))
    h = historyReducer(h, { type: 'change', doc: d('1'), at: 0 })
    h = historyReducer(h, { type: 'change', doc: d('2'), at: 10 })
    h = historyReducer(h, { type: 'undo' })
    expect(h.present.title).toBe('1')
    expect(canRedo(h)).toBe(true)
    h = historyReducer(h, { type: 'redo' })
    expect(h.present.title).toBe('2')
    h = historyReducer(h, { type: 'undo' })
    h = historyReducer(h, { type: 'change', doc: d('3'), at: 20 })
    expect(canRedo(h)).toBe(false)
    h = historyReducer(h, { type: 'undo' })
    h = historyReducer(h, { type: 'undo' })
    expect(h.present.title).toBe('0')
    expect(canUndo(h)).toBe(false)
    expect(historyReducer(h, { type: 'undo' })).toBe(h)
  })
  it('coalesces typing in one field into one step', () => {
    let h = initialHistory(d(''))
    h = historyReducer(h, { type: 'change', doc: d('a'), group: 'title', at: 0 })
    h = historyReducer(h, { type: 'change', doc: d('ab'), group: 'title', at: 200 })
    h = historyReducer(h, { type: 'change', doc: d('abc'), group: 'title', at: 400 })
    expect(h.past).toHaveLength(1)
    h = historyReducer(h, { type: 'change', doc: d('abcd'), group: 'title', at: 400 + COALESCE_MS + 1 })
    expect(h.past).toHaveLength(2)
    expect(historyReducer(h, { type: 'undo' }).present.title).toBe('abc')
  })
  it('limits the history and resets', () => {
    let h = initialHistory(d('0'))
    for (let i = 1; i <= HISTORY_LIMIT + 20; i++) h = historyReducer(h, { type: 'change', doc: d(String(i)), at: i })
    expect(h.past).toHaveLength(HISTORY_LIMIT)
    h = historyReducer(h, { type: 'reset', doc: d('x') })
    expect(canUndo(h)).toBe(false)
    expect(h.present.title).toBe('x')
  })
})

describe('local text', () => {
  it('reads by tag, language, en, first', () => {
    expect(localText({ en: 'Plant', tr: 'Tesis' }, 'tr-TR')).toBe('Tesis')
    expect(localText({ de: 'Werk' }, 'fr')).toBe('Werk')
    expect(localText('Plant', 'tr')).toBe('Plant')
  })
  it('edits one language and keeps the others', () => {
    expect(setLocalText('Plant', 'en', 'Factory')).toBe('Factory')
    expect(setLocalText('Plant', 'tr', 'Tesis')).toEqual({ en: 'Plant', tr: 'Tesis' })
    expect(setLocalText({ en: 'Plant', tr: 'Tesis' }, 'tr', 'Fabrika')).toEqual({ en: 'Plant', tr: 'Fabrika' })
    expect(setLocalText({ en: 'Plant', tr: 'Tesis' }, 'tr', '')).toEqual({ en: 'Plant' })
  })
})

describe('JSON validation', () => {
  it('accepts a built document', () => {
    const { doc } = addWidget(emptyDoc('T'), { type: 'timeseries', queries: [{ ref: 'A', source: 'telemetry', entity: 'X', series: [{ field: 'v', fn: 'avg' }] }] }, { w: 12, h: 8 })
    expect(validateDoc(JSON.parse(JSON.stringify(doc))).ok).toBe(true)
  })
  it('reports problems by path', () => {
    const bad = {
      schema: 'other', title: 5, time: {}, elements: { '1bad': { type: 'stat', queries: [{ ref: 'A', source: 'nope' }, { ref: 'A', source: 'alarms' }] } },
      layout: { kind: 'grid', sections: [{ id: 's', items: [{ element: 'ghost', x: 20, y: 0, w: 6, h: 0 }] }] },
      variables: [{ name: 'x', kind: 'object' }, { name: 'x', kind: 'text' }],
    }
    const result = validateDoc(bad)
    expect(result.ok).toBe(false)
    if (result.ok) return
    const found = result.problems.map((p) => `${p.path}:${p.code}`)
    expect(found).toEqual(expect.arrayContaining([
      'schema:schema', 'title:type', 'time.from:required', 'elements.1bad:id', 'elements.1bad.queries[0].source:enum',
      'elements.1bad.queries[1].ref:duplicate', 'layout.sections[0].items[0].element:unknownElement', 'layout.sections[0].items[0].w:range',
      'layout.sections[0].items[0].h:range', 'variables[0].entity:required', 'variables[1].name:duplicate',
    ]))
  })
  it('rejects text that is not JSON', () => {
    expect(parseDoc('{').ok).toBe(false)
    expect(parseDoc(JSON.stringify({ ...emptyDoc('x'), schema: DASHBOARD_SCHEMA })).ok).toBe(true)
  })
})

describe('query helpers', () => {
  it('splits and joins variable conditions', () => {
    const filter = { and: [{ field: 'Status', op: 'eq', value: 'Open' }, { field: 'Machine', op: 'in', param: 'machine' }] } as const
    const split = splitCriteria(filter as never)
    expect(split.params).toEqual([{ field: 'Machine', op: 'in', param: 'machine' }])
    expect(split.criteria).toEqual({ field: 'Status', op: 'eq', value: 'Open' })
    expect(joinCriteria(split.criteria, split.params)).toEqual(filter)
    expect(joinCriteria(null, [{ field: '', op: 'in', param: 'x' }])).toBeUndefined()
    expect(splitCriteria({ field: 'M', op: 'in', param: 'this' })).toEqual({ criteria: null, params: [{ field: 'M', op: 'in', param: 'this' }] })
  })
  it('picks the next free ref and sorts thresholds', () => {
    expect(nextRef([{ ref: 'A', source: 'alarms' }, { ref: 'C', source: 'alarms' }])).toBe('B')
    expect(sortThresholds([{ value: 80, color: 'red' }, { value: null, color: 'green' }, { value: 50, color: 'yellow' }]).map((s) => s.value)).toEqual([null, 50, 80])
  })
})

describe('conflict handling', () => {
  it('treats 409 and 412 as a version conflict', () => {
    expect(isDashboardConflict(new KeelApiError(409, { code: 'concurrency' }, 'Conflict'))).toBe(true)
    expect(isDashboardConflict(new KeelApiError(412, undefined, 'Precondition failed'))).toBe(true)
    expect(isDashboardConflict(new KeelApiError(400, undefined, 'Bad'))).toBe(false)
    expect(isDashboardConflict(new Error('x'))).toBe(false)
  })
})
