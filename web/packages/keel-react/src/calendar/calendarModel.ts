// Work calendar editor model: definition JSON ⇄ form model, and validation mirroring the server's limits (see README "Work calendars").
import { WEEKDAYS, type CalendarDefinition, type CalendarHoliday, type CalendarShift, type Weekday, type WorkCalendar } from '../api/calendarTypes'
import type { WeekStart } from '../api/criteriaTypes'

/** Calendar and shift names: a letter, then letters, digits, `_` and `-`; 1–64 characters. */
export const CALENDAR_NAME = /^[A-Za-z][A-Za-z0-9_-]{0,63}$/
/** Wall time `HH:mm` (00:00–23:59). */
export const HHMM = /^([01]\d|2[0-3]):[0-5]\d$/
const DATE = /^\d{4}-\d{2}-\d{2}$/
export const MAX_SHIFTS = 12
export const MAX_HOLIDAYS = 366

export interface ShiftForm {
  /** Row key (not sent). */
  key: string
  name: string
  caption: string
  start: string
  end: string
  days: Weekday[]
}

export interface HolidayForm {
  key: string
  date: string
  name: string
  yearly: boolean
}

export interface CalendarForm {
  name: string
  caption: string
  productionDayStart: string
  /** True: `workingDays` is not sent (the server derives it from the shifts, Monday–Friday without shifts). */
  workingDaysAuto: boolean
  workingDays: Weekday[]
  shifts: ShiftForm[]
  holidays: HolidayForm[]
}

let keySeq = 0
const nextKey = (prefix: string) => `${prefix}${++keySeq}`

const sortDays = (days: readonly Weekday[]): Weekday[] => WEEKDAYS.filter((d) => days.includes(d))

/** A new shift row (06:00–14:00, Monday–Friday). */
export const newShift = (name = ''): ShiftForm => ({ key: nextKey('s'), name, caption: '', start: '06:00', end: '14:00', days: ['mon', 'tue', 'wed', 'thu', 'fri'] })

/** A new holiday row. */
export const newHoliday = (date = ''): HolidayForm => ({ key: nextKey('h'), date, name: '', yearly: true })

/** The form of a stored calendar, or of a new one (`null`). */
export const toForm = (calendar: Pick<WorkCalendar, 'name' | 'caption' | 'definition'> | null): CalendarForm => {
  const d: CalendarDefinition = calendar?.definition ?? {}
  return {
    name: calendar?.name ?? '',
    caption: calendar?.caption ?? '',
    productionDayStart: d.productionDayStart ?? '00:00',
    workingDaysAuto: d.workingDays === undefined,
    workingDays: sortDays(d.workingDays ?? ['mon', 'tue', 'wed', 'thu', 'fri']),
    shifts: (d.shifts ?? []).map((s) => ({ key: nextKey('s'), name: s.name, caption: s.caption ?? '', start: s.start, end: s.end, days: sortDays(s.days) })),
    holidays: (d.holidays ?? []).map((h) => ({ key: nextKey('h'), date: h.date, name: h.name, yearly: !!h.yearly })),
  }
}

/** The definition JSON of a form: trimmed texts, Monday-first days; optional parts only when set. */
export const toDefinition = (form: CalendarForm): CalendarDefinition => {
  const definition: CalendarDefinition = { productionDayStart: form.productionDayStart }
  if (!form.workingDaysAuto) definition.workingDays = sortDays(form.workingDays)
  definition.shifts = form.shifts.map((s): CalendarShift => {
    const caption = s.caption.trim()
    return { name: s.name.trim(), ...(caption ? { caption } : {}), start: s.start, end: s.end, days: sortDays(s.days) }
  })
  definition.holidays = form.holidays.map((h): CalendarHoliday => ({ date: h.date, name: h.name.trim(), ...(h.yearly ? { yearly: true } : {}) }))
  return definition
}

/** Does the shift cross midnight (`end <= start`: ends on the next day; equal = 24 hours)? */
export const crossesMidnight = (shift: Pick<CalendarShift, 'start' | 'end'>): boolean => HHMM.test(shift.start) && HHMM.test(shift.end) && shift.end <= shift.start

const validDate = (date: string): boolean => {
  if (!DATE.test(date)) return false
  const [y, m, d] = date.split('-').map(Number) as [number, number, number]
  const at = new Date(Date.UTC(y, m - 1, d))
  return at.getUTCFullYear() === y && at.getUTCMonth() === m - 1 && at.getUTCDate() === d
}

/**
 * Validation errors by field path (`name`, `productionDayStart`, `shifts`, `shifts.2.start`, `holidays.0.date`…) to message keys of
 * `calendars.error.*`. Empty: valid. `isNew`: the name is entered (it cannot change later).
 */
export const validateForm = (form: CalendarForm, isNew: boolean): Record<string, string> => {
  const errors: Record<string, string> = {}
  if (isNew && !CALENDAR_NAME.test(form.name.trim())) errors.name = 'calendars.error.name'
  if (!HHMM.test(form.productionDayStart)) errors.productionDayStart = 'calendars.error.time'
  if (!form.workingDaysAuto && form.workingDays.length === 0) errors.workingDays = 'calendars.error.days'
  if (form.shifts.length > MAX_SHIFTS) errors.shifts = 'calendars.error.maxShifts'
  const names = new Set<string>()
  form.shifts.forEach((s, i) => {
    const name = s.name.trim()
    if (!CALENDAR_NAME.test(name)) errors[`shifts.${i}.name`] = 'calendars.error.name'
    else if (names.has(name.toLowerCase())) errors[`shifts.${i}.name`] = 'calendars.error.duplicateShift'
    names.add(name.toLowerCase())
    if (!HHMM.test(s.start)) errors[`shifts.${i}.start`] = 'calendars.error.time'
    if (!HHMM.test(s.end)) errors[`shifts.${i}.end`] = 'calendars.error.time'
    if (s.days.length === 0) errors[`shifts.${i}.days`] = 'calendars.error.days'
  })
  if (form.holidays.length > MAX_HOLIDAYS) errors.holidays = 'calendars.error.maxHolidays'
  const dates = new Set<string>()
  form.holidays.forEach((h, i) => {
    if (!validDate(h.date)) errors[`holidays.${i}.date`] = 'calendars.error.date'
    else {
      // The same date twice (yearly holidays: the same month / day twice).
      const key = h.yearly ? `y:${h.date.slice(5)}` : `d:${h.date}`
      if (dates.has(key)) errors[`holidays.${i}.date`] = 'calendars.error.duplicateDate'
      dates.add(key)
    }
    if (!h.name.trim()) errors[`holidays.${i}.name`] = 'calendars.error.holidayName'
  })
  return errors
}

const WEEK_START_INDEX: Record<WeekStart, number> = { mon: 0, sun: 6, sat: 5 }

/** The weekdays in the order of a week starting on `weekStart` (Sunday-first for en-US, Monday-first for de-DE). */
export const weekOrder = (weekStart: WeekStart): Weekday[] => {
  const i = WEEK_START_INDEX[weekStart]
  return [...WEEKDAYS.slice(i), ...WEEKDAYS.slice(0, i)]
}

/** Short weekday names in `locale` ("Mo", "Mon", "Pzt"), from a known Monday (2024-01-01) in UTC. */
export const weekdayLabels = (locale: string, style: 'short' | 'narrow' | 'long' = 'short'): Record<Weekday, string> => {
  const format = new Intl.DateTimeFormat(locale, { weekday: style, timeZone: 'UTC' })
  const labels = {} as Record<Weekday, string>
  WEEKDAYS.forEach((d, i) => {
    labels[d] = format.format(Date.UTC(2024, 0, 1 + i))
  })
  return labels
}

/** Toggles `day` in `days` (result Monday-first). */
export const toggleDay = (days: readonly Weekday[], day: Weekday, on: boolean): Weekday[] =>
  sortDays(on ? [...days.filter((d) => d !== day), day] : days.filter((d) => d !== day))

/** "Early 06:00–14:00, Late 14:00–22:00, Night 22:00–06:00 (+1)" style summary pieces of the shifts. */
export const shiftSummary = (definition: CalendarDefinition): { name: string; start: string; end: string; nextDay: boolean }[] =>
  (definition.shifts ?? []).map((s) => ({ name: s.caption || s.name, start: s.start, end: s.end, nextDay: crossesMidnight(s) }))
