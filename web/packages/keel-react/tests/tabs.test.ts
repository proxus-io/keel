import { describe, expect, it } from 'vitest'
import {
  emptyTabs,
  nextActive,
  parseTabs,
  replacesTabContent,
  serializeTabs,
  tabKeyOf,
  tabsReducer,
  type TabsAction,
  type TabsState,
} from '../src/shell/views/tabsModel'
import { hostsDetail, viewTargetOf, type ViewTarget } from '../src/shell/views/viewTarget'
import type { DetailOpenMode } from '../src/settings/settings'

const list = (entityId: string, view?: string): ViewTarget => ({
  kind: 'list',
  entityId,
  viewId: view,
  pathname: `/${entityId}`,
  search: view ? { view } : {},
})
const detail = (entityId: string, id: string, search: Record<string, unknown> = {}): ViewTarget => ({
  kind: 'detail',
  entityId,
  id,
  pathname: `/${entityId}/${id}`,
  search,
})
const create = (entityId: string): ViewTarget => ({ kind: 'create', entityId, pathname: `/${entityId}/new`, search: {} })

const go = (state: TabsState, target: ViewTarget | null, mode: DetailOpenMode = 'page', maxTabs = 10, replace = false): TabsState =>
  tabsReducer(state, { type: 'navigate', target, replace, mode, maxTabs })
const run = (actions: TabsAction[], state: TabsState = emptyTabs): TabsState => actions.reduce(tabsReducer, state)
const keys = (state: TabsState) => state.tabs.map((t) => t.key)

describe('tab keys', () => {
  it('identify one tab per list view, object and create form', () => {
    expect(tabKeyOf(list('Customer'))).toBe('list:Customer:')
    expect(tabKeyOf(list('Customer', 'vip'))).toBe('list:Customer:vip')
    expect(tabKeyOf(detail('Customer', '7'))).toBe('detail:Customer:7')
    expect(tabKeyOf(create('Customer'))).toBe('create:Customer')
  })

  it('reads view targets from route matches', () => {
    expect(viewTargetOf('detail', { entityId: 'Customer', id: '7' }, '/Customer/7', {})).toMatchObject({ kind: 'detail', id: '7' })
    expect(viewTargetOf('detail', { entityId: 'Customer' }, '/Customer', {})).toBeNull()
    expect(viewTargetOf(undefined, { entityId: 'Customer' }, '/Customer', {})).toBeNull()
    expect(viewTargetOf('list', { entityId: 'Customer' }, '/Customer', { view: 'vip' })?.viewId).toBe('vip')
  })

  it('never hosts owner-collection details next to a list', () => {
    expect(hostsDetail('drawer', detail('Order', '1'))).toBe(true)
    expect(hostsDetail('drawer', detail('Order', '1', { from: 'Customer/7' }))).toBe(false)
    expect(hostsDetail('page', detail('Order', '1'))).toBe(false)
    expect(hostsDetail('split', list('Order'))).toBe(false)
  })
})

describe('tabs reducer', () => {
  it('opens a tab per view and activates existing ones', () => {
    let s = go(emptyTabs, list('Customer'))
    s = go(s, detail('Customer', '7'))
    s = go(s, list('Order'))
    expect(keys(s)).toEqual(['list:Customer:', 'detail:Customer:7', 'list:Order:'])
    expect(s.active).toBe('list:Order:')
    s = go(s, list('Customer'))
    expect(s.tabs).toHaveLength(3)
    expect(s.active).toBe('list:Customer:')
  })

  it('deactivates on a page that is not a model view and keeps the tabs', () => {
    const s = go(go(emptyTabs, list('Customer')), null)
    expect(s.active).toBeNull()
    expect(s.tabs).toHaveLength(1)
  })

  it('shows drawer and split details inside the list tab', () => {
    for (const mode of ['drawer', 'split'] as const) {
      let s = go(emptyTabs, list('Customer', 'vip'), mode)
      s = go(s, detail('Customer', '7'), mode)
      expect(keys(s)).toEqual(['list:Customer:vip'])
      expect(s.tabs[0]!.target.kind).toBe('detail')
      expect(s.tabs[0]!.list?.viewId).toBe('vip')
    }
  })

  it('lands a deep-linked drawer detail in the entity default list tab', () => {
    const s = go(emptyTabs, detail('Customer', '7'), 'drawer')
    expect(keys(s)).toEqual(['list:Customer:'])
    expect(s.tabs[0]!.kind).toBe('list')
    expect(s.tabs[0]!.list?.pathname).toBe('/Customer')
  })

  it('turns a saved create form into the object tab', () => {
    let s = go(go(emptyTabs, list('Customer')), create('Customer'))
    s = go(s, detail('Customer', '9'), 'page', 10, true)
    expect(keys(s)).toEqual(['list:Customer:', 'detail:Customer:9'])
    expect(s.tabs[1]!.kind).toBe('detail')
    expect(s.active).toBe('detail:Customer:9')
  })

  it('evicts the least recently used clean tab beyond maxTabs, never a dirty one', () => {
    let s = go(emptyTabs, list('A'), 'page', 3)
    s = go(s, list('B'), 'page', 3)
    s = go(s, list('C'), 'page', 3)
    s = tabsReducer(s, { type: 'dirty', key: 'list:A:', dirty: true })
    s = go(s, list('D'), 'page', 3)
    expect(keys(s)).toEqual(['list:A:', 'list:C:', 'list:D:'])
    s = tabsReducer(s, { type: 'dirty', key: 'list:C:', dirty: true })
    s = go(s, list('E'), 'page', 3)
    expect(keys(s)).toEqual(['list:A:', 'list:C:', 'list:E:'])
    s = tabsReducer(s, { type: 'dirty', key: 'list:E:', dirty: true })
    s = go(s, list('F'), 'page', 3)
    // Every other tab is dirty: the strip grows rather than losing unsaved work.
    expect(keys(s)).toEqual(['list:A:', 'list:C:', 'list:E:', 'list:F:'])
  })

  it('activates the right neighbour after closing, else the left one', () => {
    const s = run([
      { type: 'navigate', target: list('A'), replace: false, mode: 'page', maxTabs: 10 },
      { type: 'navigate', target: list('B'), replace: false, mode: 'page', maxTabs: 10 },
      { type: 'navigate', target: list('C'), replace: false, mode: 'page', maxTabs: 10 },
      { type: 'navigate', target: list('B'), replace: false, mode: 'page', maxTabs: 10 },
    ])
    expect(nextActive(s, ['list:B:'])).toBe('list:C:')
    expect(nextActive(s, ['list:B:', 'list:C:'])).toBe('list:A:')
    expect(nextActive(s, ['list:A:'])).toBe('list:B:')
    expect(nextActive(s, keys(s))).toBeNull()
    const closed = tabsReducer(s, { type: 'close', keys: ['list:B:'] })
    expect(keys(closed)).toEqual(['list:A:', 'list:C:'])
    expect(closed.active).toBe('list:C:')
    expect(tabsReducer(s, { type: 'close', keys: ['nope'] })).toBe(s)
  })

  it('tracks dirty flags and captions without needless updates', () => {
    const s = go(emptyTabs, detail('Customer', '7'))
    const dirty = tabsReducer(s, { type: 'dirty', key: 'detail:Customer:7', dirty: true })
    expect(dirty.tabs[0]!.dirty).toBe(true)
    expect(tabsReducer(dirty, { type: 'dirty', key: 'detail:Customer:7', dirty: true })).toBe(dirty)
    const named = tabsReducer(s, { type: 'caption', key: 'detail:Customer:7', caption: 'Acme' })
    expect(named.tabs[0]!.caption).toBe('Acme')
  })

  it('guards only navigations that replace a tab content', () => {
    let s = go(emptyTabs, list('Customer'), 'drawer')
    s = go(s, detail('Customer', '7'), 'drawer')
    expect(replacesTabContent(s, 'list:Customer:', detail('Customer', '8'), 'drawer')).toBe(true)
    expect(replacesTabContent(s, 'list:Customer:', list('Customer'), 'drawer')).toBe(true)
    expect(replacesTabContent(s, 'list:Customer:', detail('Customer', '7'), 'drawer')).toBe(false)
    expect(replacesTabContent(s, 'list:Customer:', list('Order'), 'drawer')).toBe(false)
    const page = go(emptyTabs, detail('Customer', '7'))
    expect(replacesTabContent(page, 'detail:Customer:7', detail('Customer', '8'), 'page')).toBe(false)
  })
})

describe('tab persistence', () => {
  it('round-trips without dirty flags', () => {
    let s = go(go(emptyTabs, list('Customer')), detail('Customer', '7'))
    s = tabsReducer(s, { type: 'dirty', key: 'detail:Customer:7', dirty: true })
    const back = parseTabs(serializeTabs(s))
    expect(keys(back)).toEqual(keys(s))
    expect(back.active).toBe('detail:Customer:7')
    expect(back.tabs.every((t) => !t.dirty)).toBe(true)
    expect(back.clock).toBe(s.clock)
  })

  it('drops malformed data', () => {
    expect(parseTabs(null)).toEqual(emptyTabs)
    expect(parseTabs('{oops')).toEqual(emptyTabs)
    expect(parseTabs(JSON.stringify({ v: 2, tabs: [] }))).toEqual(emptyTabs)
    const raw = JSON.stringify({
      v: 1,
      active: 'gone',
      tabs: [{ key: 'x', kind: 'evil', entityId: 'A', target: list('A') }, { key: 'list:A:', kind: 'list', entityId: 'A', target: { kind: 'list' } }],
    })
    expect(parseTabs(raw)).toEqual({ tabs: [], active: null, clock: 0 })
  })
})
