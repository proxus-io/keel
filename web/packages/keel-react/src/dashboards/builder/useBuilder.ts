// State of the dashboard builder: the undo history of the document, sharing, selection, save (If-Match; 409 → conflict), the local
// draft autosave and the delete-with-undo toast.

import { notifications } from '@mantine/notifications'
import { useNavigate } from '@tanstack/react-router'
import { useEffect, useReducer, useRef, useState } from 'react'
import { errorMessage } from '../../api/client'
import { currentLocale, t } from '../../i18n/i18n'
import type { DashboardDoc } from '../model/doc'
import type { DashboardRecord, DashboardSharing } from '../model/wire'
import { isDashboardConflict } from '../api/dashboardsApi'
import { useDashboardMutation } from '../api/hooks'
import { dashPaths } from './dashPaths'
import { clearDraft, loadDraft, saveDraft, type StoredDraft } from './model/draftStore'
import { duplicateWidget, removeWidget } from './model/docOps'
import { canRedo, canUndo, historyReducer, initialHistory } from './model/history'
import { localText, setLocalText } from './model/localText'

export interface BuilderInit {
  /** Null for a new dashboard (first save creates it). */
  record: DashboardRecord | null
  doc: DashboardDoc
  sharing: DashboardSharing
  canShare: boolean
}

const DRAFT_DELAY_MS = 800

export const draftKey = (record: DashboardRecord | null) => record?.id ?? 'new'

export function useBuilder(init: BuilderInit) {
  const navigate = useNavigate()
  const mutation = useDashboardMutation()
  const [history, dispatch] = useReducer(historyReducer, init.doc, initialHistory)
  const [saved, setSaved] = useState({ doc: init.doc, sharing: init.sharing, version: init.record?.version ?? null })
  const [sharing, setSharing] = useState(init.sharing)
  const [selected, setSelected] = useState<string | null>(null)
  const [conflict, setConflict] = useState(false)
  const [pendingDraft, setPendingDraft] = useState<StoredDraft | null>(() => {
    const draft = loadDraft(draftKey(init.record))
    return draft && JSON.stringify(draft.doc) !== JSON.stringify(init.doc) ? draft : null
  })
  const doc = history.present
  const dirty = doc !== saved.doc || sharing !== saved.sharing
  const latest = useRef(doc)
  const dirtyRef = useRef(dirty)
  const allowLeave = useRef(false)
  useEffect(() => {
    latest.current = doc
    dirtyRef.current = dirty
  }, [doc, dirty])

  const id = init.record?.id ?? null
  const key = draftKey(init.record)
  const baseVersion = saved.version
  useEffect(() => {
    if (!dirty) return
    const timer = setTimeout(() => saveDraft(key, { doc, baseVersion, savedAt: new Date().toISOString() }), DRAFT_DELAY_MS)
    return () => clearTimeout(timer)
  }, [doc, dirty, key, baseVersion])

  const change = (next: DashboardDoc, group?: string) => dispatch({ type: 'change', doc: next, group, at: Date.now() })
  const selectedExists = selected !== null && !!doc.elements[selected]

  const removeSelected = () => {
    if (!selected || !doc.elements[selected]) return
    const title = localText(doc.elements[selected].title, currentLocale()) || selected
    const after = removeWidget(doc, selected)
    change(after)
    setSelected(null)
    const toast = `keel-dashbuild-removed-${Date.now()}`
    notifications.show({
      id: toast,
      message: t('dashbuild.widgetRemoved', { title }),
      autoClose: 6000,
      withCloseButton: true,
      onClick: () => {
        // Undo only while nothing else changed since the removal.
        if (latest.current === after) dispatch({ type: 'undo' })
        notifications.hide(toast)
      },
      style: { cursor: 'pointer' },
    })
  }

  const duplicateSelected = () => {
    if (!selected) return
    const copy = duplicateWidget(doc, selected)
    if (!copy) return
    change(copy.doc)
    setSelected(copy.id)
  }

  const markSaved = (record: DashboardRecord, savedDoc: DashboardDoc) => {
    clearDraft(key)
    setSaved({ doc: savedDoc, sharing, version: record.version ?? null })
  }

  /** Saves; resolves true when stored. A version conflict opens the conflict dialog. */
  const save = async (message?: string): Promise<boolean> => {
    const savedDoc = doc
    try {
      if (!id) {
        const record = await mutation.mutateAsync({ kind: 'create', body: { doc: savedDoc, sharing } })
        if (!record) return false
        clearDraft(key)
        setSaved({ doc: savedDoc, sharing, version: record.version ?? null })
        notifications.show({ color: 'green', message: t('dashbuild.saved') })
        allowLeave.current = true
        void navigate({ to: dashPaths.edit(record.id), replace: true })
        return true
      }
      const record = await mutation.mutateAsync({
        kind: 'update',
        id,
        version: saved.version ?? 0,
        body: { doc: savedDoc, sharing, ...(message ? { message } : {}) },
      })
      if (record) markSaved(record, savedDoc)
      notifications.show({ color: 'green', message: t('dashbuild.saved') })
      return true
    } catch (error) {
      if (isDashboardConflict(error)) setConflict(true)
      else notifications.show({ color: 'red', title: t('dashbuild.saveFailed'), message: errorMessage(error) })
      return false
    }
  }

  /** Stores the current document as a new personal dashboard (conflict way out) and opens it. */
  const saveAsCopy = async () => {
    const title = localText(doc.title, currentLocale())
    const copy = { ...doc, title: setLocalText(doc.title, currentLocale(), t('dashbuild.copyTitle', { title })) }
    try {
      const record = await mutation.mutateAsync({ kind: 'create', body: { doc: copy, sharing: { scope: 'personal' } } })
      if (!record) return
      clearDraft(key)
      setSaved({ doc, sharing, version: saved.version })
      setConflict(false)
      allowLeave.current = true
      void navigate({ to: dashPaths.edit(record.id) })
    } catch (error) {
      notifications.show({ color: 'red', title: t('dashbuild.saveFailed'), message: errorMessage(error) })
    }
  }

  /** Replaces the editor state with a stored record (reload after a conflict, restore of a version). */
  const resetTo = (record: DashboardRecord) => {
    clearDraft(key)
    dispatch({ type: 'reset', doc: record.doc })
    setSharing(record.sharing)
    setSaved({ doc: record.doc, sharing: record.sharing, version: record.version ?? null })
    setSelected(null)
    setConflict(false)
  }

  const discard = () => {
    clearDraft(key)
    dispatch({ type: 'reset', doc: saved.doc })
    setSharing(saved.sharing)
    setSelected(null)
  }

  const restoreDraft = () => {
    if (pendingDraft) change(pendingDraft.doc)
    setPendingDraft(null)
  }
  const dropDraft = () => {
    clearDraft(key)
    setPendingDraft(null)
  }

  return {
    id,
    doc,
    change,
    dirty,
    /** Unsaved changes at navigation time (leave guard). */
    isDirty: () => dirtyRef.current && !allowLeave.current,
    version: saved.version,
    sharing,
    setSharing,
    canShare: init.canShare,
    selected: selectedExists ? selected : null,
    setSelected,
    undo: () => dispatch({ type: 'undo' }),
    redo: () => dispatch({ type: 'redo' }),
    canUndo: canUndo(history),
    canRedo: canRedo(history),
    removeSelected,
    duplicateSelected,
    save,
    saving: mutation.isPending,
    conflict,
    closeConflict: () => setConflict(false),
    saveAsCopy,
    resetTo,
    discard,
    pendingDraft,
    restoreDraft,
    dropDraft,
  }
}

export type Builder = ReturnType<typeof useBuilder>
