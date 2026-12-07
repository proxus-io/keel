/**
 * Wall time ↔ instant in an IANA time zone, with the browser's Intl data only (no tz library). All user-facing date-time input and
 * display go through the viewer zone (`currentTimeZone()`), never the browser's local zone.
 *
 * DST rule (same as Temporal's `disambiguation: 'compatible'`, and java.time / .NET defaults):
 * - gap (a wall time that does not exist, e.g. 02:30 when clocks jump 02:00 → 03:00): moved FORWARD by the gap length (→ 03:30);
 * - overlap (a wall time that happens twice, e.g. 02:30 when clocks fall back 03:00 → 02:00): the EARLIER instant (the first 02:30).
 * Editors show a hint for both cases (`kind` of {@link zonedWallToInstant}).
 */

/** A wall-clock time: month 1–12. */
export interface WallTime {
  year: number
  month: number
  day: number
  hour: number
  minute: number
  second?: number
  millisecond?: number
}

export type WallKind = 'ok' | 'gap' | 'overlap'

const formats = new Map<string, Intl.DateTimeFormat>()

const formatOf = (zone: string): Intl.DateTimeFormat => {
  let f = formats.get(zone)
  if (!f) {
    f = new Intl.DateTimeFormat('en-US-u-ca-gregory-nu-latn', {
      timeZone: zone, hourCycle: 'h23', year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', second: 'numeric',
    })
    formats.set(zone, f)
  }
  return f
}

/** Is `zone` an IANA zone id the browser knows? */
export const isValidTimeZone = (zone: string | null | undefined): zone is string => {
  if (!zone) return false
  try {
    formatOf(zone)
    return true
  } catch {
    return false
  }
}

/** The browser's IANA zone ('UTC' when unknown). A suggestion only: the viewer zone comes from the server (meta.timeZone). */
export const browserTimeZone = (): string => {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
  } catch {
    return 'UTC'
  }
}

/** The zone date-times are shown and typed in: `zone` (the viewer zone) when valid, else the browser's. */
export const effectiveZone = (zone: string | null | undefined): string => (isValidTimeZone(zone) ? zone : browserTimeZone())

/** The wall time of `instant` (ms) in `zone`. */
export const instantToWall = (instant: number, zone: string): WallTime => {
  const parts = formatOf(zone).formatToParts(new Date(instant))
  const get = (type: Intl.DateTimeFormatPartTypes) => Number(parts.find((p) => p.type === type)?.value ?? 0)
  const ms = ((instant % 1000) + 1000) % 1000
  return { year: get('year'), month: get('month'), day: get('day'), hour: get('hour') % 24, minute: get('minute'), second: get('second'), millisecond: ms }
}

const wallAsUtc = (w: WallTime): number => {
  const d = new Date(0)
  d.setUTCFullYear(w.year, w.month - 1, w.day)
  d.setUTCHours(w.hour, w.minute, w.second ?? 0, w.millisecond ?? 0)
  return d.getTime()
}

/** Offset of `zone` from UTC at `instant`, in minutes (Berlin summer: 120, Chicago winter: -360). */
export const zoneOffsetMinutes = (instant: number, zone: string): number => Math.round((wallAsUtc(instantToWall(instant, zone)) - instant) / 60_000)

const DAY = 86_400_000

/**
 * The instant of a wall time in `zone`: `kind` tells whether the wall time existed once (`ok`), never (`gap`: moved forward by the
 * gap length) or twice (`overlap`: the earlier instant).
 */
export const zonedWallToInstant = (wall: WallTime, zone: string): { instant: number; kind: WallKind } => {
  const local = wallAsUtc(wall)
  // Offsets in force around the wall time: a transition is never closer than a day to another one in real zone data.
  const before = zoneOffsetMinutes(local - DAY, zone)
  const after = zoneOffsetMinutes(local + DAY, zone)
  const candidates = [...new Set([before, zoneOffsetMinutes(local, zone), after])]
    .map((offset) => local - offset * 60_000)
    .filter((instant) => wallAsUtc(instantToWall(instant, zone)) === local)
    .sort((a, b) => a - b)
  if (candidates.length === 0) return { instant: local - before * 60_000, kind: 'gap' }
  return { instant: candidates[0]!, kind: candidates.length > 1 ? 'overlap' : 'ok' }
}

const pad = (n: number, width = 2) => String(n).padStart(width, '0')

/** "YYYY-MM-DD HH:mm:ss" (the value format of Mantine's date pickers) of a wall time. */
export const wallToString = (w: WallTime): string =>
  `${pad(w.year, 4)}-${pad(w.month)}-${pad(w.day)} ${pad(w.hour)}:${pad(w.minute)}:${pad(w.second ?? 0)}`

/** Parses "YYYY-MM-DD", "YYYY-MM-DD HH:mm" or "YYYY-MM-DD[ T]HH:mm:ss" wall text; null when malformed. */
export const parseWall = (text: string): WallTime | null => {
  const m = /^(\d{4})-(\d{2})-(\d{2})(?:[ T](\d{2}):(\d{2})(?::(\d{2})(?:\.(\d{1,3}))?)?)?$/.exec(text.trim())
  if (!m) return null
  const [year, month, day, hour, minute, second] = [m[1], m[2], m[3], m[4], m[5], m[6]].map((v) => Number(v ?? 0)) as [number, number, number, number, number, number]
  if (month < 1 || month > 12 || day < 1 || day > 31 || hour > 23 || minute > 59 || second > 59) return null
  return { year, month, day, hour, minute, second, millisecond: m[7] ? Number(m[7].padEnd(3, '0')) : 0 }
}

/** Picker value ("YYYY-MM-DD HH:mm:ss" wall time in `zone`) of an instant (ms or ISO text); null when empty or invalid. */
export const instantToPicker = (value: number | string | null | undefined, zone: string): string | null => {
  if (value === null || value === undefined || value === '') return null
  const ms = typeof value === 'number' ? value : Date.parse(value)
  return Number.isNaN(ms) ? null : wallToString(instantToWall(ms, zone))
}

/** The instant of a picker value (wall time in `zone`), with its gap / overlap kind; null when empty or malformed. */
export const pickerToInstant = (text: string | null | undefined, zone: string): { instant: number; kind: WallKind } | null => {
  const wall = text ? parseWall(text) : null
  return wall ? zonedWallToInstant(wall, zone) : null
}

/** The first instant of the calendar day "YYYY-MM-DD" in `zone` (midnight; 01:00 where midnight falls in a DST gap). */
export const startOfDayInZone = (date: string, zone: string): number | null => {
  const wall = parseWall(date)
  return wall ? zonedWallToInstant({ ...wall, hour: 0, minute: 0, second: 0, millisecond: 0 }, zone).instant : null
}

/** Short name of `zone` at `instant` in `locale` ("CST", "GMT+3"); the zone id when unknown. */
export const zoneShortName = (zone: string, locale: string, instant: number = Date.now()): string => {
  try {
    return new Intl.DateTimeFormat(locale, { timeZone: zone, timeZoneName: 'short' }).formatToParts(new Date(instant)).find((p) => p.type === 'timeZoneName')?.value ?? zone
  } catch {
    return zone
  }
}

/** "UTC+05:30", "UTC−06:00", "UTC" for an offset in minutes. */
export const offsetLabel = (minutes: number): string => {
  if (minutes === 0) return 'UTC'
  const abs = Math.abs(minutes)
  return `UTC${minutes < 0 ? '−' : '+'}${pad(Math.floor(abs / 60))}:${pad(abs % 60)}`
}

/** Does the viewer zone differ from the browser's (then times show a zone suffix)? Compared by current offset rules, not ids only. */
export const zoneDiffersFromBrowser = (zone: string | null | undefined, instant: number = Date.now()): boolean => {
  if (!isValidTimeZone(zone)) return false
  const browser = browserTimeZone()
  if (zone === browser) return false
  // Same rules under another name (Europe/Istanbul vs Asia/Istanbul): compare offsets across the year.
  const probes = [0, 1, 2, 3].map((q) => instant + q * 91 * DAY)
  return probes.some((p) => zoneOffsetMinutes(p, zone) !== zoneOffsetMinutes(p, browser))
}

/** IANA zones the browser knows (Intl.supportedValuesOf), else a small fallback list. */
export const supportedTimeZones = (): string[] => {
  const intl = Intl as { supportedValuesOf?: (key: string) => string[] }
  try {
    const zones = intl.supportedValuesOf?.('timeZone')
    if (zones && zones.length > 0) return zones.includes('UTC') ? zones : ['UTC', ...zones]
  } catch {
    // older engines
  }
  return ['UTC', 'Europe/London', 'Europe/Berlin', 'Europe/Istanbul', 'America/New_York', 'America/Chicago', 'America/Los_Angeles', 'Asia/Tokyo', 'Asia/Kolkata', 'Australia/Sydney']
}
