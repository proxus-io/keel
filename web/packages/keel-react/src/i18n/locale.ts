/**
 * The formatting locale (numbers, dates, first day of the week) is separate from the UI language (which strings): an English UI may
 * format as de-DE. The server resolves it (meta.formatLocale: user ?? organization ?? browser ?? language); the browser's own tag is
 * only the fallback until meta arrives.
 */

/** First day of the week: Mantine's DayOfWeek numbering (0 = Sunday, 1 = Monday, 6 = Saturday). */
export type WeekStartDay = 0 | 1 | 6
export type WeekStartSetting = 'mon' | 'sun' | 'sat'

/** Is `tag` a well-formed BCP-47 tag the browser accepts? */
export const isValidLocaleTag = (tag: string | null | undefined): tag is string => {
  if (!tag || tag.length > 35) return false
  try {
    return Intl.getCanonicalLocales(tag).length === 1
  } catch {
    return false
  }
}

const languageOf = (tag: string): string => tag.toLowerCase().split(/[-_]/)[0]!

/**
 * The formatting locale: the app's or the user's / organization's choice, else the server's resolved one, else the browser's full tag
 * (de-CH, not de), else the UI language. The browser's tag is skipped when the UI is in another language that the browser's language
 * could have had (a catalog exists): the user or their profile chose that language on purpose (Turkish UI on an en-US browser formats
 * as Turkish), while a German browser under an English UI without a German catalog keeps German formats.
 */
export const resolveFormatLocale = (options: {
  explicit?: string | null
  server?: string | null
  browser?: string | null
  uiLanguage: string
  catalogs?: readonly string[]
}): string => {
  const canonical = (tag: string) => Intl.getCanonicalLocales(tag)[0]!
  for (const tag of [options.explicit, options.server]) if (isValidLocaleTag(tag)) return canonical(tag)
  const browser = options.browser
  if (isValidLocaleTag(browser)) {
    const language = languageOf(browser)
    const chosenOther = language !== languageOf(options.uiLanguage) && (options.catalogs ?? []).some((c) => languageOf(c) === language)
    if (!chosenOther) return canonical(browser)
  }
  return options.uiLanguage
}

/** Regions whose week starts on Sunday or Saturday (CLDR weekData); every other region starts on Monday. */
const SUNDAY = new Set(
  'AG AS BD BR BS BT BW BZ CA CN CO DM DO ET GT GU HK HN ID IL IN JM JP KE KH KR LA MH MM MO MT MX MZ NI NP PA PE PH PK PR PT PY SA SG SV TH TT TW UM US VE VI WS YE ZA ZW'.split(' '),
)
const SATURDAY = new Set('AE AF BH DJ DZ EG IQ IR JO KW LY OM QA SD SY'.split(' '))

const regionOf = (locale: string): string | undefined => {
  try {
    const l = new Intl.Locale(locale)
    return l.region ?? l.maximize().region
  } catch {
    return undefined
  }
}

/** Week start of a region from the embedded CLDR table (engines without Intl.Locale week info). */
export const weekStartFromTable = (locale: string): WeekStartDay => {
  const region = regionOf(locale)
  return region && SUNDAY.has(region) ? 0 : region && SATURDAY.has(region) ? 6 : 1
}

interface WeekInfo {
  firstDay: number
  weekend?: number[]
}

/** Intl.Locale week info (`getWeekInfo()`, older engines: the `weekInfo` getter); null when unsupported. */
export const intlWeekInfo = (locale: string): WeekInfo | null => {
  try {
    const l = new Intl.Locale(locale) as Intl.Locale & { getWeekInfo?: () => WeekInfo; weekInfo?: WeekInfo }
    const info = typeof l.getWeekInfo === 'function' ? l.getWeekInfo() : l.weekInfo
    return info && typeof info.firstDay === 'number' ? info : null
  } catch {
    return null
  }
}

const fromIso = (day: number): WeekStartDay => (day === 7 ? 0 : day === 6 ? 6 : 1)

/** The first day of the week: the server's resolved `weekStart` (meta) wins, else the locale's (Intl week info, else the CLDR table). */
export const resolveWeekStart = (locale: string, setting?: string | null): WeekStartDay => {
  if (setting === 'sun') return 0
  if (setting === 'sat') return 6
  if (setting === 'mon') return 1
  const info = intlWeekInfo(locale)
  return info ? fromIso(info.firstDay) : weekStartFromTable(locale)
}

export type DayOfWeek = 0 | 1 | 2 | 3 | 4 | 5 | 6

/** Weekend days (Mantine numbering) of a locale; Saturday and Sunday when unknown (Friday and Saturday where the week starts Saturday). */
export const weekendOf = (locale: string): DayOfWeek[] => {
  const info = intlWeekInfo(locale)
  if (info?.weekend) return info.weekend.map((d) => (d % 7) as DayOfWeek)
  return SATURDAY.has(regionOf(locale) ?? '') ? [5, 6] : [0, 6]
}
