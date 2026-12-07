import type { LiveAlarm } from './alarmModel'

/** Alarm events of the change stream for in-app listeners (toasts); the alarm queries are invalidated by `LiveUpdates`. */
const listeners = new Set<(alarm: LiveAlarm) => void>()

export const subscribeAlarms = (listener: (alarm: LiveAlarm) => void): (() => void) => {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export const publishAlarm = (alarm: LiveAlarm): void => {
  for (const l of listeners) {
    try {
      l(alarm)
    } catch {
      // a failing listener must not stop the others
    }
  }
}
