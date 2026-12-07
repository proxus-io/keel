// Relative calendar periods (criteria `inPeriod`), a port of Keel.Runtime PeriodRange / KeelTimeZones: local calendar days in an
// IANA zone, computed with Intl.DateTimeFormat only (no date library).

import type { DatePeriod, WeekStart } from './criteriaTypes'

const DAY = 86_400_000
const formatters = new Map<string, Intl.DateTimeFormat>()

const formatter = (zone: string): Intl.DateTimeFormat => {
  let f = formatters.get(zone)
  if (!f) {
    f = new Intl.DateTimeFormat('en-US', {
      timeZone: zone, hourCycle: 'h23', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit',
    })
    formatters.set(zone, f)
  }
  return f
}

/** True when `zone` is an IANA zone this runtime knows. */
export const isKnownZone = (zone: string): boolean => {
  try {
    formatter(zone)
    return true
  } catch {
    return false
  }
}

/** The zone, falling back to UTC when it is unknown or empty. */
const safeZone = (zone: string | null | undefined): string => (zone && isKnownZone(zone) ? zone : 'UTC')

/** Local wall-clock fields of instant `ms` in `zone`. */
const wall = (ms: number, zone: string): { y: number; m: number; d: number; h: number; mi: number; s: number } => {
  const parts: Record<string, number> = {}
  for (const p of formatter(zone).formatToParts(new Date(ms))) if (p.type !== 'literal') parts[p.type] = Number(p.value)
  return { y: parts.year ?? 1970, m: parts.month ?? 1, d: parts.day ?? 1, h: (parts.hour ?? 0) % 24, mi: parts.minute ?? 0, s: parts.second ?? 0 }
}

/** UTC offset (ms) of `zone` at instant `ms` (whole seconds). */
export const zoneOffset = (ms: number, zone: string): number => {
  const w = wall(ms, safeZone(zone))
  const asUtc = Date.UTC(w.y, w.m - 1, w.d, w.h, w.mi, w.s)
  return asUtc - (ms - (((ms % 1000) + 1000) % 1000))
}

const pad = (n: number, len = 2) => String(n).padStart(len, '0')
const isoOf = (utcMidnight: number): string => new Date(utcMidnight).toISOString().slice(0, 10)
const dayMs = (iso: string): number => Date.UTC(Number(iso.slice(0, 4)), Number(iso.slice(5, 7)) - 1, Number(iso.slice(8, 10)))

/** The local calendar date (`YYYY-MM-DD`) of instant `ms` in `zone`. */
export const localDate = (ms: number, zone: string | null | undefined): string => {
  const w = wall(ms, safeZone(zone))
  return `${pad(w.y, 4)}-${pad(w.m)}-${pad(w.d)}`
}

/**
 * The UTC instant of local wall time (`YYYY-MM-DD`, minutes after midnight) in `zone`: a time in a DST gap moves forward to the first
 * valid quarter hour, an ambiguous time (DST overlap) takes the earlier instant — like the server.
 */
export const fromLocal = (date: string, minutes: number, zone: string | null | undefined): number => {
  const z = safeZone(zone)
  for (let m = minutes; m < minutes + 24 * 60; m += 15) {
    const local = dayMs(date) + m * 60_000
    // Candidate instants for each offset seen around this wall time; keep those that map back to it, earliest first.
    const offsets = new Set([zoneOffset(local - DAY / 2, z), zoneOffset(local, z), zoneOffset(local + DAY / 2, z)])
    const hits = [...offsets].map((o) => local - o).filter((t) => zoneOffset(t, z) === local - t).sort((a, b) => a - b)
    if (hits.length > 0) return hits[0] as number
  }
  return dayMs(date) + minutes * 60_000
}

/** The UTC instant where local day `date` (`YYYY-MM-DD`) starts in `zone`. */
export const startOfLocalDay = (date: string, zone: string | null | undefined): number => fromLocal(date, 0, zone)

/** `date` plus `days` calendar days. */
export const addDays = (date: string, days: number): string => isoOf(dayMs(date) + days * DAY)

const addMonths = (date: string, months: number): string => {
  const y = Number(date.slice(0, 4))
  const m = Number(date.slice(5, 7)) - 1 + months
  return isoOf(Date.UTC(y + Math.floor(m / 12), ((m % 12) + 12) % 12, 1))
}

const weekDay: Record<WeekStart, number> = { sun: 0, mon: 1, sat: 6 }

export interface PeriodDays {
  /** First local day (inclusive). */
  start: string
  /** Day after the last local day (exclusive). */
  end: string
}

/**
 * The local days `[start, end)` of a relative period at instant `now` in `zone` (week start `weekStart`). Business periods (shifts,
 * production days) need the work calendar, which only the server knows: they get the calendar-day approximation (this / last
 * production day = today / yesterday, a shift = today) so callers never crash; the client evaluator treats them as UNKNOWN instead.
 */
export const periodDays = (period: DatePeriod, days: number | undefined, now: number, zone: string | null | undefined,
  weekStart: WeekStart = 'mon'): PeriodDays => {
  const today = localDate(now, zone)
  const dow = new Date(dayMs(today)).getUTCDay()
  const week = addDays(today, -((dow - weekDay[weekStart] + 7) % 7))
  const month = today.slice(0, 8) + '01'
  const quarter = `${today.slice(0, 4)}-${pad(Math.floor((Number(today.slice(5, 7)) - 1) / 3) * 3 + 1)}-01`
  const year = today.slice(0, 4) + '-01-01'
  const n = days ?? 1
  switch (period) {
    case 'today': return { start: today, end: addDays(today, 1) }
    case 'yesterday': return { start: addDays(today, -1), end: today }
    case 'tomorrow': return { start: addDays(today, 1), end: addDays(today, 2) }
    case 'thisWeek': return { start: week, end: addDays(week, 7) }
    case 'lastWeek': return { start: addDays(week, -7), end: week }
    case 'nextWeek': return { start: addDays(week, 7), end: addDays(week, 14) }
    case 'thisMonth': return { start: month, end: addMonths(month, 1) }
    case 'lastMonth': return { start: addMonths(month, -1), end: month }
    case 'thisQuarter': return { start: quarter, end: addMonths(quarter, 3) }
    case 'lastQuarter': return { start: addMonths(quarter, -3), end: quarter }
    case 'thisYear': return { start: year, end: addMonths(year, 12) }
    case 'lastYear': return { start: addMonths(year, -12), end: year }
    case 'lastNDays': return { start: addDays(today, 1 - n), end: addDays(today, 1) }
    case 'nextNDays': return { start: addDays(today, 1), end: addDays(today, 1 + n) }
    case 'productionDay':
    case 'thisShift':
    case 'lastShift': return { start: today, end: addDays(today, 1) }
    case 'lastProductionDay': return { start: addDays(today, -1), end: today }
  }
}

/** The period as UTC instants `[start, end)` of the local midnights in `zone` (DateTime members). */
export const periodInstants = (period: DatePeriod, days: number | undefined, now: number, zone: string | null | undefined,
  weekStart: WeekStart = 'mon'): { start: number; end: number } => {
  const d = periodDays(period, days, now, zone, weekStart)
  return { start: startOfLocalDay(d.start, zone), end: startOfLocalDay(d.end, zone) }
}

let weekStart: WeekStart = 'mon'

/** The caller's first day of the week (resolved by KeelProvider from meta `weekStart` and the settings; Monday until then). */
export const currentWeekStart = (): WeekStart => weekStart

/** Remembers meta's `weekStart` (servers before it send none: Monday) and returns `meta` unchanged. */
export const rememberWeekStart = <T extends { weekStart?: string }>(meta: T): T => {
  weekStart = meta.weekStart === 'sun' || meta.weekStart === 'sat' ? meta.weekStart : 'mon'
  return meta
}
