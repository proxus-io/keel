// Autosaved builder drafts in localStorage, one per dashboard ("new" for an unsaved one): restored after a crash or a closed tab.

import type { DashboardDoc } from '../../model/doc'
import { validateDoc } from './validate'

export interface StoredDraft {
  doc: DashboardDoc
  /** Server version the draft started from (null: new dashboard). */
  baseVersion: number | null
  savedAt: string
}

const key = (id: string) => `keel.dashboards.draft.${id}`

const storage = (): Storage | null => {
  try {
    return typeof localStorage === 'undefined' ? null : localStorage
  } catch {
    return null
  }
}

export const loadDraft = (id: string, store: Storage | null = storage()): StoredDraft | null => {
  const raw = store?.getItem(key(id))
  if (!raw) return null
  try {
    const parsed = JSON.parse(raw) as Partial<StoredDraft>
    const checked = validateDoc(parsed.doc)
    if (!checked.ok || typeof parsed.savedAt !== 'string') return null
    return { doc: checked.doc, baseVersion: typeof parsed.baseVersion === 'number' ? parsed.baseVersion : null, savedAt: parsed.savedAt }
  } catch {
    return null
  }
}

export const saveDraft = (id: string, draft: StoredDraft, store: Storage | null = storage()): void => {
  try {
    store?.setItem(key(id), JSON.stringify(draft))
  } catch {
    // quota exceeded: the draft is a safety net only
  }
}

export const clearDraft = (id: string, store: Storage | null = storage()): void => {
  try {
    store?.removeItem(key(id))
  } catch {
    // ignore
  }
}
