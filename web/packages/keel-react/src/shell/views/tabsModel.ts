import type { DetailOpenMode } from '../../settings/settings'
import { paths } from '../paths'
import { hostsDetail, locationKey, type ViewKind, type ViewTarget } from './viewTarget'

/**
 * One open view of the tabbed shell. `kind` is the tab's own kind: a `list` tab may currently show one of its objects next to the list
 * (drawer / split: `target` is that detail, `list` the list itself); `detail` and `create` tabs hold one form.
 */
export interface ViewTab {
  key: string
  kind: ViewKind
  entityId: string
  /** What the tab shows now (its URL). */
  target: ViewTarget
  /** The tab's list (list tabs). */
  list?: ViewTarget
  /** Last known caption (the object's display value); the strip falls back to the entity caption. */
  caption?: string
  /** Unsaved changes in the tab's form: such a tab is never closed without asking and never evicted. */
  dirty: boolean
  /** Logical clock of the last activation (eviction closes the least recently used clean tab). */
  lastActive: number
}

export interface TabsState {
  tabs: ViewTab[]
  /** The active tab; null while a page that is not a model view (home, settings, an app route) is shown. */
  active: string | null
  clock: number
}

export const emptyTabs: TabsState = { tabs: [], active: null, clock: 0 }

export type TabsAction =
  | {
      type: 'navigate'
      /** The new location (null: not a model view). */
      target: ViewTarget | null
      /** The navigation replaced the history entry (e.g. a created object's form replacing its create form). */
      replace: boolean
      mode: DetailOpenMode
      maxTabs: number
    }
  | { type: 'close'; keys: string[] }
  | { type: 'dirty'; key: string; dirty: boolean }
  | { type: 'caption'; key: string; caption: string | undefined }
  | { type: 'restore'; state: TabsState }

/** The tab identity of a location: one tab per list (and named view), per object, and one create form per entity. */
export const tabKeyOf = (target: ViewTarget): string =>
  target.kind === 'list'
    ? `list:${target.entityId}:${target.viewId ?? ''}`
    : target.kind === 'detail'
      ? `detail:${target.entityId}:${target.id}`
      : `create:${target.entityId}`

/**
 * Where a navigation lands: the active list tab of the same entity when the detail opens next to its list (drawer / split), else the
 * entity's default list tab for such a detail (deep link), else the location's own tab.
 */
export const landingKey = (state: TabsState, target: ViewTarget, mode: DetailOpenMode): string => {
  if (hostsDetail(mode, target)) {
    const active = state.tabs.find((t) => t.key === state.active)
    if (active?.kind === 'list' && active.entityId === target.entityId) return active.key
    const existing = state.tabs.find((t) => t.kind === 'list' && t.entityId === target.entityId)
    return existing?.key ?? `list:${target.entityId}:`
  }
  return tabKeyOf(target)
}

const touch = (state: TabsState, key: string, change: (tab: ViewTab) => ViewTab): TabsState => {
  const clock = state.clock + 1
  return {
    tabs: state.tabs.map((t) => (t.key === key ? { ...change(t), lastActive: clock } : t)),
    active: key,
    clock,
  }
}

/** Closes the least recently used clean, inactive tabs until at most `max` are open (dirty tabs are never closed). */
export const evict = (state: TabsState, max: number): TabsState => {
  let tabs = state.tabs
  while (tabs.length > max) {
    const candidates = tabs.filter((t) => !t.dirty && t.key !== state.active)
    if (candidates.length === 0) break
    const oldest = candidates.reduce((a, b) => (b.lastActive < a.lastActive ? b : a))
    tabs = tabs.filter((t) => t.key !== oldest.key)
  }
  return tabs === state.tabs ? state : { ...state, tabs }
}

const navigate = (state: TabsState, action: Extract<TabsAction, { type: 'navigate' }>): TabsState => {
  const { target, mode } = action
  if (!target) return state.active === null ? state : { ...state, active: null }
  const active = state.tabs.find((t) => t.key === state.active)
  // A saved create form becomes the new object's tab (the form navigates with replace).
  if (action.replace && active?.kind === 'create' && target.kind === 'detail' && target.entityId === active.entityId && !hostsDetail(mode, target)) {
    const key = tabKeyOf(target)
    if (!state.tabs.some((t) => t.key === key)) {
      const morphed = touch(state, active.key, (t) => ({ ...t, key, kind: 'detail', target, caption: undefined }))
      return { ...morphed, active: key }
    }
    return touch({ ...state, tabs: state.tabs.filter((t) => t.key !== active.key) }, key, (t) => ({ ...t, target }))
  }
  const key = landingKey(state, target, mode)
  if (state.tabs.some((t) => t.key === key)) {
    return touch(state, key, (t) => ({ ...t, target, list: target.kind === 'list' ? target : t.list }))
  }
  const list: ViewTarget | undefined =
    target.kind === 'list' ? target : key.startsWith('list:') ? { kind: 'list', entityId: target.entityId, pathname: paths.list(target.entityId), search: {} } : undefined
  const tab: ViewTab = {
    key,
    kind: key.startsWith('list:') ? 'list' : target.kind,
    entityId: target.entityId,
    target,
    list,
    dirty: false,
    lastActive: state.clock + 1,
  }
  return evict({ tabs: [...state.tabs, tab], active: key, clock: state.clock + 1 }, action.maxTabs)
}

/** The tab to show after closing `keys`: the active one if it stays, else its right (then left) neighbour among the remaining tabs. */
export const nextActive = (state: TabsState, keys: readonly string[]): string | null => {
  if (state.active === null || !keys.includes(state.active)) return state.active
  const index = state.tabs.findIndex((t) => t.key === state.active)
  const after = state.tabs.slice(index + 1).find((t) => !keys.includes(t.key))
  const before = [...state.tabs.slice(0, index)].reverse().find((t) => !keys.includes(t.key))
  return (after ?? before)?.key ?? null
}

export const tabsReducer = (state: TabsState, action: TabsAction): TabsState => {
  switch (action.type) {
    case 'navigate':
      return navigate(state, action)
    case 'close': {
      if (!action.keys.some((k) => state.tabs.some((t) => t.key === k))) return state
      return { ...state, tabs: state.tabs.filter((t) => !action.keys.includes(t.key)), active: nextActive(state, action.keys) }
    }
    case 'dirty':
      return state.tabs.some((t) => t.key === action.key && t.dirty !== action.dirty)
        ? { ...state, tabs: state.tabs.map((t) => (t.key === action.key ? { ...t, dirty: action.dirty } : t)) }
        : state
    case 'caption':
      return state.tabs.some((t) => t.key === action.key && t.caption !== action.caption)
        ? { ...state, tabs: state.tabs.map((t) => (t.key === action.key ? { ...t, caption: action.caption } : t)) }
        : state
    case 'restore':
      return action.state
  }
}

/** Would a navigation to `target` replace what the tab `key` shows (so its unsaved form must be guarded)? */
export const replacesTabContent = (state: TabsState, key: string, target: ViewTarget, mode: DetailOpenMode): boolean => {
  const tab = state.tabs.find((t) => t.key === key)
  if (!tab) return false
  return landingKey(state, target, mode) === key && locationKey(target) !== locationKey(tab.target)
}

/** The persisted form (no dirty flags: unsaved edits do not survive a reload). */
export const serializeTabs = (state: TabsState): string =>
  JSON.stringify({ v: 1, active: state.active, clock: state.clock, tabs: state.tabs.map((t) => ({ ...t, dirty: false })) })

const isTarget = (value: unknown): value is ViewTarget => {
  const v = value as ViewTarget | null
  return !!v && typeof v === 'object' && (v.kind === 'list' || v.kind === 'detail' || v.kind === 'create') && typeof v.entityId === 'string'
    && typeof v.pathname === 'string' && !!v.search && typeof v.search === 'object' && !Array.isArray(v.search)
}

/** Reads a persisted state; anything malformed yields no tabs (stored data is never trusted to be well-formed). */
export const parseTabs = (raw: string | null): TabsState => {
  if (!raw) return emptyTabs
  try {
    const parsed = JSON.parse(raw) as { v?: number; active?: unknown; clock?: unknown; tabs?: unknown }
    if (parsed.v !== 1 || !Array.isArray(parsed.tabs)) return emptyTabs
    const tabs: ViewTab[] = []
    for (const item of parsed.tabs as Partial<ViewTab>[]) {
      if (!item || typeof item.key !== 'string' || !isTarget(item.target) || (item.list !== undefined && !isTarget(item.list))) continue
      if (item.kind !== 'list' && item.kind !== 'detail' && item.kind !== 'create') continue
      if (typeof item.entityId !== 'string' || tabs.some((t) => t.key === item.key)) continue
      tabs.push({
        key: item.key,
        kind: item.kind,
        entityId: item.entityId,
        target: item.target,
        list: item.list,
        caption: typeof item.caption === 'string' ? item.caption : undefined,
        dirty: false,
        lastActive: typeof item.lastActive === 'number' ? item.lastActive : 0,
      })
    }
    const active = typeof parsed.active === 'string' && tabs.some((t) => t.key === parsed.active) ? parsed.active : null
    const clock = Math.max(typeof parsed.clock === 'number' ? parsed.clock : 0, ...tabs.map((t) => t.lastActive))
    return { tabs, active, clock }
  } catch {
    return emptyTabs
  }
}
