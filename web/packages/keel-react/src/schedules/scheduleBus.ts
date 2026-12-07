// Opens the schedule dialog from any menu (menus unmount on close, so the dialog lives in <ScheduleDialogHost /> in the shell).
import type { ScheduleDraft } from './scheduleModel'

let current: ScheduleDraft | null = null
const listeners = new Set<() => void>()

const emit = () => {
  for (const l of listeners) l()
}

/** Opens the dialog with `draft` (a new schedule or subscription, or `draftOf(schedule)` to edit one). */
export const openScheduleDialog = (draft: ScheduleDraft): void => {
  current = draft
  emit()
}

export const closeScheduleDialog = (): void => {
  current = null
  emit()
}

export const scheduleDialogDraft = (): ScheduleDraft | null => current

export const subscribeScheduleDialog = (listener: () => void): (() => void) => {
  listeners.add(listener)
  return () => listeners.delete(listener)
}
