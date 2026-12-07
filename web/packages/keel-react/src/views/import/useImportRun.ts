import { useCallback, useEffect, useRef, useState } from 'react'
import { KeelApiError } from '../../api/client'
import type { ImportProgress, ImportStreamEvent } from '../../api/importTypes'

type ResultEvent = Extract<ImportStreamEvent, { event: 'result' }>

export interface ImportRunState {
  running: boolean
  total: number
  progress: ImportProgress | null
  result: ResultEvent | null
  error: unknown
}

const idle: ImportRunState = { running: false, total: 0, progress: null, result: null, error: null }

/** Folds one stream event into the run state (pure; an `error` event becomes a KeelApiError with the server's problem). */
export const foldEvent = (state: ImportRunState, e: ImportStreamEvent): ImportRunState => {
  switch (e.event) {
    case 'start':
      return { ...state, total: e.total }
    case 'progress':
      return { ...state, progress: { done: e.done, new: e.new, update: e.update, unchanged: e.unchanged, error: e.error, committed: e.committed } }
    case 'result':
      return { ...state, result: e }
    case 'error':
      return { ...state, error: new KeelApiError(e.status, { status: e.status, code: e.code, detail: e.detail, traceId: e.traceId }, e.detail) }
    default:
      return state
  }
}

/**
 * Runs a preview or commit stream with an AbortController and exposes its state. Aborting (or unmounting) stops reading; the
 * server stops at its next row and rolls back what was not committed.
 */
export function useImportRun() {
  const [state, setState] = useState<ImportRunState>(idle)
  const controller = useRef<AbortController | null>(null)

  const abort = useCallback(() => {
    controller.current?.abort()
    controller.current = null
  }, [])

  useEffect(() => abort, [abort])

  const run = useCallback(async (start: (signal: AbortSignal) => AsyncGenerator<ImportStreamEvent>): Promise<ImportRunState> => {
    controller.current?.abort()
    const own = new AbortController()
    controller.current = own
    let current: ImportRunState = { ...idle, running: true }
    setState(current)
    try {
      for await (const event of start(own.signal)) {
        current = foldEvent(current, event)
        setState(current)
      }
    } catch (error) {
      if (!own.signal.aborted) current = { ...current, error }
    }
    current = { ...current, running: false }
    if (!current.result && !current.error && !own.signal.aborted) current = { ...current, error: new Error('The import stream ended early.') }
    if (controller.current === own) controller.current = null
    setState(current)
    return current
  }, [])

  const reset = useCallback(() => setState(idle), [])

  return { ...state, run, abort, reset }
}
