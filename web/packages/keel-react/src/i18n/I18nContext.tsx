import { createContext, use } from 'react'
import { t, type MessageArgs, type MessageKey } from './i18n'

export interface KeelI18n {
  /** Current UI locale ("en", "tr"). */
  locale: string
  /** IANA time zone of date-time values (undefined: the browser's). */
  timeZone: string | undefined
  /** Formatting locale (BCP-47, e.g. "de-CH"): numbers, dates, input patterns. Independent of the UI language `locale`. */
  formatLocale: string
  /** First day of the week (0 Sunday, 1 Monday, 6 Saturday): the server's `weekStart`, else the formatting locale's. */
  weekStart: 0 | 1 | 6
  /** Locales offered by the switcher (server locales that have a UI catalog). */
  locales: string[]
  /** Switches the UI and the server texts to `locale` (persisted in localStorage). */
  setLocale: (locale: string) => void
  t: (key: MessageKey, args?: MessageArgs) => string
  /** The organization locked the language (`ui.locale`): the switcher is hidden. */
  localeLocked?: boolean
}

const fallback: KeelI18n = { locale: 'en', timeZone: undefined, formatLocale: 'en', weekStart: 0, locales: ['en'], setLocale: () => {}, t }

export const I18nContext = createContext<KeelI18n>(fallback)

/** Locale, time zone, switcher and `t` (components below KeelProvider remount on a locale change, so `t` may be called directly too). */
export const useI18n = (): KeelI18n => use(I18nContext)
