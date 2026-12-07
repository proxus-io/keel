// Times shown in a site's (business) zone instead of the viewer zone: the business-time line, alarm times and zone suffixes.
import type { BusinessTime } from '../api/calendarTypes'
import { formatDateTime } from '../format'
import { currentFormatLocale, currentTimeZone, t } from '../i18n/i18n'
import { browserTimeZone, effectiveZone, isValidTimeZone, offsetLabel, zoneOffsetMinutes } from '../i18n/zone'

const DAY = 86_400_000

/** Do two zones follow the same rules (same id, or the same offsets across the year, e.g. Europe/Istanbul and Asia/Istanbul)? */
export const sameZoneRules = (a: string, b: string, instant: number = Date.now()): boolean => {
  if (a === b) return true
  if (!isValidTimeZone(a) || !isValidTimeZone(b)) return false
  return [0, 1, 2, 3].every((q) => zoneOffsetMinutes(instant + q * 91 * DAY, a) === zoneOffsetMinutes(instant + q * 91 * DAY, b))
}

/** The viewer zone (meta `timeZone` via KeelProvider), else the browser's. */
export const viewerZone = (): string => effectiveZone(currentTimeZone() ?? browserTimeZone())

/**
 * The suffix shown next to times displayed in `display` instead of the viewer zone: `· Europe/Berlin`, `· UTC`; `perSite` (display
 * null: every site in its own zone) gives `· {perSite}`. Null when the displayed zone is the viewer's.
 */
export const zoneSuffix = (display: string | null, viewer: string = viewerZone(), perSite = t('zoneMode.perSite')): string | null => {
  if (display === null) return `· ${perSite}`
  return sameZoneRules(display, viewer) ? null : `· ${display}`
}

/** Medium date + short time of an instant in `zone`, in the formatting locale. */
export const formatInZone = (instant: number | string, zone: string, locale: string = currentFormatLocale(),
  options: Intl.DateTimeFormatOptions = { dateStyle: 'medium', timeStyle: 'short' }): string => {
  const ms = typeof instant === 'number' ? instant : Date.parse(instant)
  if (Number.isNaN(ms)) return String(instant)
  try {
    return new Intl.DateTimeFormat(locale, { ...options, timeZone: zone }).format(ms)
  } catch {
    return new Intl.DateTimeFormat(locale, options).format(ms)
  }
}

/**
 * An alarm time: in the alarm's business zone (`timeZone` of the alarm item) with the zone as suffix when it differs from the viewer
 * zone ("7 Dec 2026, 14:03 · Europe/Berlin"); without one, in the viewer zone as every other date-time.
 */
export const formatAlarmTime = (iso: string, zone: string | null | undefined, viewer: string = viewerZone(), locale: string = currentFormatLocale()): string => {
  if (!zone || !isValidTimeZone(zone) || sameZoneRules(zone, viewer)) return formatDateTime(iso)
  return `${formatInZone(iso, zone, locale)} · ${zone}`
}

/** A calendar date (`YYYY-MM-DD`) as "7 Dec" / "Dec 7" in `locale` (no year: the line is about now). */
export const shortDate = (date: string, locale: string = currentFormatLocale()): string => {
  const ms = Date.parse(`${date}T00:00:00Z`)
  return Number.isNaN(ms) ? date : new Intl.DateTimeFormat(locale, { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(ms)
}

/** The pieces of the business-time line; times in the SITE zone, formatted in the formatting locale. */
export interface BusinessTimeParts {
  time: string
  zone: string
  offset: string
  productionDay: string
  shift: string | null
  holiday: string | null
  workingDay: boolean
  /** The object has no zone of its own: the organization's applies. */
  tenantZone: boolean
}

export const businessTimeParts = (bt: BusinessTime, locale: string = currentFormatLocale()): BusinessTimeParts => ({
  time: formatInZone(bt.at, bt.timeZone, locale, { hour: '2-digit', minute: '2-digit' }),
  zone: bt.timeZone,
  offset: offsetLabel(bt.offsetMinutes),
  productionDay: shortDate(bt.productionDate, locale),
  shift: bt.shift?.name ?? null,
  holiday: bt.holiday,
  workingDay: bt.workingDay,
  tenantZone: bt.zoneSource === 'tenant',
})

/** "Local time at site: 14:03 · Europe/Berlin (UTC+01:00) · production day 7 Dec · Early shift" in the UI language. */
export const businessTimeText = (bt: BusinessTime, locale: string = currentFormatLocale()): string => {
  const p = businessTimeParts(bt, locale)
  const pieces = [
    t('businessTime.at', { time: p.time }),
    `${p.zone} (${p.offset})`,
    t('businessTime.productionDay', { date: p.productionDay }),
  ]
  if (p.shift) pieces.push(t('businessTime.shift', { shift: p.shift }))
  if (p.holiday) pieces.push(t('businessTime.holiday', { name: p.holiday }))
  else if (!p.workingDay) pieces.push(t('businessTime.nonWorking'))
  return pieces.join(' · ')
}
