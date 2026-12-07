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

const hosts: ((primary: boolean) => void)[] = []

/** Registers a mounted dialog host; the first registered one is told it is primary. Returns the release function. */
export const claimDialogHost = (setPrimary: (primary: boolean) => void): (() => void) => {
  hosts.push(setPrimary)
  hosts[0]!(true)
  return () => {
    const i = hosts.indexOf(setPrimary)
    if (i >= 0) hosts.splice(i, 1)
    if (i === 0 && hosts[0]) hosts[0](true)
  }
}
