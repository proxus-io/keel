// Undo / redo of the builder: a reducer over document states (documents are immutable, so states share structure). Typing into one
// field coalesces into one step (same `group` within COALESCE_MS).

import type { DashboardDoc } from '../../model/doc'

export const HISTORY_LIMIT = 100
export const COALESCE_MS = 1000

export interface History {
  past: DashboardDoc[]
  present: DashboardDoc
  future: DashboardDoc[]
  /** Coalescing key and time of the last change. */
  last: { group: string; at: number } | null
}

export type HistoryAction =
  | { type: 'change'; doc: DashboardDoc; group?: string; at: number }
  | { type: 'undo' }
  | { type: 'redo' }
  /** Replaces everything (load, save result, restore, discard). */
  | { type: 'reset'; doc: DashboardDoc }

export const initialHistory = (doc: DashboardDoc): History => ({ past: [], present: doc, future: [], last: null })

export const historyReducer = (state: History, action: HistoryAction): History => {
  switch (action.type) {
    case 'change': {
      if (action.doc === state.present) return state
      const coalesce = !!action.group && state.last?.group === action.group && action.at - state.last.at < COALESCE_MS && state.past.length > 0
      const past = coalesce ? state.past : [...state.past, state.present].slice(-HISTORY_LIMIT)
      return { past, present: action.doc, future: [], last: action.group ? { group: action.group, at: action.at } : null }
    }
    case 'undo': {
      const previous = state.past[state.past.length - 1]
      if (!previous) return state
      return { past: state.past.slice(0, -1), present: previous, future: [state.present, ...state.future], last: null }
    }
    case 'redo': {
      const next = state.future[0]
      if (!next) return state
      return { past: [...state.past, state.present], present: next, future: state.future.slice(1), last: null }
    }
    case 'reset':
      return initialHistory(action.doc)
  }
}

export const canUndo = (state: History): boolean => state.past.length > 0
export const canRedo = (state: History): boolean => state.future.length > 0
