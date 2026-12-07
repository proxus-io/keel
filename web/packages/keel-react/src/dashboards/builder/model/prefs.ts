// Per-browser dashboard preferences (starred, recently opened) in localStorage, observable with useDashboardPrefs.

import { useSyncExternalStore } from 'react'

export interface DashboardPrefs {
  starred: string[]
  recent: string[]
}

const KEY = 'keel.dashboards.prefs'
const MAX_RECENT = 10
const EMPTY: DashboardPrefs = { starred: [], recent: [] }
const listeners = new Set<() => void>()
let cache: { raw: string | null; value: DashboardPrefs } | null = null

const storage = (): Storage | null => {
  try {
    return typeof localStorage === 'undefined' ? null : localStorage
  } catch {
    return null
  }
}

const strings = (v: unknown): string[] => (Array.isArray(v) ? v.filter((s): s is string => typeof s === 'string') : [])

export const readPrefs = (): DashboardPrefs => {
  const raw = storage()?.getItem(KEY) ?? null
  if (cache && cache.raw === raw) return cache.value
  let value = EMPTY
  try {
    const parsed = raw ? (JSON.parse(raw) as Partial<DashboardPrefs>) : null
    if (parsed) value = { starred: strings(parsed.starred), recent: strings(parsed.recent) }
  } catch {
    value = EMPTY
  }
  cache = { raw, value }
  return value
}

const write = (next: DashboardPrefs) => {
  try {
    storage()?.setItem(KEY, JSON.stringify(next))
  } catch {
    // storage full or disabled: preferences are a convenience
  }
  listeners.forEach((l) => l())
}

export const toggleStar = (id: string): void => {
  const p = readPrefs()
  write({ ...p, starred: p.starred.includes(id) ? p.starred.filter((s) => s !== id) : [...p.starred, id] })
}

export const touchRecent = (id: string): void => {
  const p = readPrefs()
  if (p.recent[0] === id) return
  write({ ...p, recent: [id, ...p.recent.filter((r) => r !== id)].slice(0, MAX_RECENT) })
}

const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export const useDashboardPrefs = (): DashboardPrefs => useSyncExternalStore(subscribe, readPrefs, () => EMPTY)
