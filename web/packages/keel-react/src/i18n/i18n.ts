import { en, type MessageKey } from './messages.en'
import { tr } from './messages.tr'
import { formatMessage } from './messageFormat'

export type { MessageKey }
export type MessageArgs = Record<string, string | number>

/** Texts of one UI locale: every key optional (missing keys fall back to English). */
export type Messages = Partial<Record<MessageKey, string>> & Record<string, string>

const catalogs = new Map<string, Record<string, string>>([
  ['en', en],
  ['tr', tr],
])

let current: { locale: string; timeZone: string | undefined; requested: string | undefined; formatLocale: string | undefined } = {
  locale: 'en',
  timeZone: undefined,
  requested: undefined,
  formatLocale: undefined,
}
let version = 0

/** Adds or overrides UI texts of a locale (e.g. an app's own keys, or a new language). */
export const registerMessages = (locale: string, messages: Messages): void => {
  catalogs.set(locale, { ...(catalogs.get(locale) ?? {}), ...messages })
  version++
}

/** Locales with a UI catalog. */
export const uiLocales = (): string[] => [...catalogs.keys()]

/** Best UI locale for a BCP 47 tag: exact (case-insensitive), then its language, then English. */
export const matchUiLocale = (tag: string | null | undefined): string => {
  if (!tag) return 'en'
  const lower = tag.toLowerCase()
  const keys = [...catalogs.keys()]
  return keys.find((k) => k.toLowerCase() === lower) ?? keys.find((k) => k.toLowerCase() === lower.split('-')[0]) ?? 'en'
}

/** Current UI locale and time zone (set by KeelProvider; read by `t` and the formatters outside React). */
export const currentLocale = (): string => current.locale
export const currentTimeZone = (): string | undefined => current.timeZone
/** The formatting locale (numbers, dates; e.g. "de-CH" under an English UI): separate from the UI language, which picks strings only. */
export const currentFormatLocale = (): string => current.formatLocale ?? current.locale
/** The locale the user or app chose explicitly (sent as X-Keel-Locale); undefined lets the server negotiate. */
export const requestedLocale = (): string | undefined => current.requested
export const i18nVersion = (): string => `${current.locale}|${current.formatLocale ?? ''}|${current.timeZone ?? ''}|${version}`

export const setI18n = (next: { locale?: string; timeZone?: string | null; requested?: string | null; formatLocale?: string | null }): void => {
  current = {
    locale: next.locale ?? current.locale,
    timeZone: next.timeZone === undefined ? current.timeZone : (next.timeZone ?? undefined),
    requested: next.requested === undefined ? current.requested : (next.requested ?? undefined),
    formatLocale: next.formatLocale === undefined ? current.formatLocale : (next.formatLocale ?? undefined),
  }
}

export { interpolate } from './messageFormat'

const lookup = (locale: string, key: string): string | undefined => {
  const exact = catalogs.get(locale)?.[key]
  if (exact !== undefined) return exact
  const language = locale.split('-')[0]!
  return (language !== locale ? catalogs.get(language)?.[key] : undefined) ?? catalogs.get('en')?.[key]
}

/** The UI text of `key` in the current locale (region → language → English → the key itself). */
export function t(key: MessageKey, args?: MessageArgs): string
export function t(key: string, args?: MessageArgs): string
export function t(key: string, args?: MessageArgs): string {
  return formatMessage(lookup(current.locale, key) ?? key, args, current.locale, currentFormatLocale())
}

/** Native display name of a locale ("English", "Türkçe"). */
export const localeName = (locale: string): string => {
  const known: Record<string, string> = { en: 'English', tr: 'Türkçe' }
  if (known[locale]) return known[locale]
  try {
    return new Intl.DisplayNames([locale], { type: 'language' }).of(locale) ?? locale
  } catch {
    return locale
  }
}
