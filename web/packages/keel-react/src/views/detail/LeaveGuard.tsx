import { useBlocker } from '@tanstack/react-router'
import { useEffect, useRef, useState } from 'react'
import { useViewHost } from '../../shell/views/ViewHost'
import { UnsavedChangesDialog } from './UnsavedChangesDialog'

export interface LeaveGuardProps {
  /** Caption of the edited entity (for the message). */
  entityCaption: string
  /** Does the form hold unsaved changes right now? Read at navigation time (a ref, not render state). */
  isDirty: () => boolean
  /** Saves the form; resolves true when it was saved (validation or server errors keep the user on the page). */
  onSave: () => Promise<boolean>
  /** Whether the form can be saved at all (read-only forms only offer Discard / Stay). */
  canSave: boolean
  /** Unsaved changes as render state (reported to the shell's tab strip). */
  dirty?: boolean
  /** The form's title (the object's display value; the tab caption). */
  title?: string
}

/**
 * Unsaved-changes guard of a detail form. Leaving the page (navigation menu, breadcrumbs, back button, another link) while the form is
 * dirty asks "Save / Don't save / Cancel"; closing or reloading the browser tab shows the browser's own confirmation. Navigations that
 * stay on the same page (search parameters such as the active tab) are not blocked. Inside the shell's view host (tabs, drawer, split)
 * only navigations that would replace this form are blocked — switching to another tab keeps the form and its edits — and the form's
 * state is reported to the host, which asks the same question when the tab is closed.
 */
export function LeaveGuard({ entityCaption, isDirty, onSave, canSave, dirty, title }: LeaveGuardProps) {
  const [saving, setSaving] = useState(false)
  const host = useViewHost()
  const blocker = useBlocker({
    shouldBlockFn: ({ current, next }) =>
      (host ? host.blocks(next as unknown as Parameters<typeof host.blocks>[0]) : current.pathname !== next.pathname) && isDirty(),
    enableBeforeUnload: () => isDirty(),
    withResolver: true,
  })
  const saveRef = useRef(onSave)
  useEffect(() => {
    saveRef.current = onSave
  }, [onSave])
  const report = host?.report
  useEffect(() => {
    report?.({ dirty: !!dirty, title, canSave, save: () => saveRef.current() })
  }, [report, dirty, title, canSave])
  useEffect(() => (report ? () => report(null) : undefined), [report])
  const open = blocker.status === 'blocked'
  const stay = () => {
    if (blocker.status === 'blocked') blocker.reset()
  }
  const discard = () => {
    if (blocker.status === 'blocked') blocker.proceed()
  }
  const save = async () => {
    setSaving(true)
    try {
      const saved = await onSave()
      if (blocker.status !== 'blocked') return
      if (saved) blocker.proceed()
      else blocker.reset() // stay on the page: the errors are shown on the form
    } finally {
      setSaving(false)
    }
  }
  return (
    <UnsavedChangesDialog
      opened={open}
      entityCaption={entityCaption}
      canSave={canSave}
      saving={saving}
      onStay={stay}
      onDiscard={discard}
      onSave={() => void save()}
    />
  )
}
