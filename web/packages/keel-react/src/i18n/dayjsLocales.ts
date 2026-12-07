import dayjs from 'dayjs'

/**
 * dayjs locales (calendar month and weekday names of the date pickers), loaded on demand: each is its own small chunk, fetched the
 * first time a user needs it. English is built in and Turkish is bundled (statically imported by KeelProvider). Unknown tags fall
 * back to the language, then English.
 */
const loaders: Record<string, () => Promise<unknown>> = {
  ar: () => import('dayjs/locale/ar'),
  cs: () => import('dayjs/locale/cs'),
  da: () => import('dayjs/locale/da'),
  de: () => import('dayjs/locale/de'),
  'de-at': () => import('dayjs/locale/de-at'),
  'de-ch': () => import('dayjs/locale/de-ch'),
  el: () => import('dayjs/locale/el'),
  'en-au': () => import('dayjs/locale/en-au'),
  'en-ca': () => import('dayjs/locale/en-ca'),
  'en-gb': () => import('dayjs/locale/en-gb'),
  'en-ie': () => import('dayjs/locale/en-ie'),
  'en-in': () => import('dayjs/locale/en-in'),
  'en-nz': () => import('dayjs/locale/en-nz'),
  es: () => import('dayjs/locale/es'),
  'es-mx': () => import('dayjs/locale/es-mx'),
  'es-us': () => import('dayjs/locale/es-us'),
  fi: () => import('dayjs/locale/fi'),
  fr: () => import('dayjs/locale/fr'),
  'fr-ca': () => import('dayjs/locale/fr-ca'),
  'fr-ch': () => import('dayjs/locale/fr-ch'),
  he: () => import('dayjs/locale/he'),
  hu: () => import('dayjs/locale/hu'),
  it: () => import('dayjs/locale/it'),
  'it-ch': () => import('dayjs/locale/it-ch'),
  ja: () => import('dayjs/locale/ja'),
  ko: () => import('dayjs/locale/ko'),
  nb: () => import('dayjs/locale/nb'),
  nl: () => import('dayjs/locale/nl'),
  pl: () => import('dayjs/locale/pl'),
  pt: () => import('dayjs/locale/pt'),
  'pt-br': () => import('dayjs/locale/pt-br'),
  ro: () => import('dayjs/locale/ro'),
  ru: () => import('dayjs/locale/ru'),
  sv: () => import('dayjs/locale/sv'),
  uk: () => import('dayjs/locale/uk'),
  zh: () => import('dayjs/locale/zh'),
  'zh-cn': () => import('dayjs/locale/zh-cn'),
  'zh-tw': () => import('dayjs/locale/zh-tw'),
}

const BUILT_IN = new Set(['en', 'tr'])

/**
 * The dayjs locale name for the pickers: names follow the UI language; the formatting locale only picks a regional variant of that
 * language (UI "en" + format "en-GB" → "en-gb"). Returns the best name already available synchronously or after `load`.
 */
export const dayjsLocaleCandidates = (uiLanguage: string, formatLocale: string): string[] => {
  const language = uiLanguage.toLowerCase().split('-')[0]!
  const format = formatLocale.toLowerCase()
  const out: string[] = []
  if (format.split('-')[0] === language) {
    const parts = format.split('-')
    const region = parts.find((p, i) => i > 0 && p.length === 2)
    if (region) out.push(`${language}-${region}`)
  }
  out.push(uiLanguage.toLowerCase(), language)
  return [...new Set(out)]
}

const available = (name: string): boolean => BUILT_IN.has(name) || dayjs.Ls[name] !== undefined

/** The first candidate dayjs already has (English otherwise). */
export const loadedDayjsLocale = (candidates: readonly string[]): string => candidates.find(available) ?? 'en'

/** Loads the first loadable candidate; resolves with the locale name to use (English when none loads). */
export const loadDayjsLocale = async (candidates: readonly string[]): Promise<string> => {
  for (const name of candidates) {
    if (available(name)) return name
    const load = loaders[name]
    if (!load) continue
    try {
      await load()
      if (available(name)) return name
    } catch {
      // offline or chunk missing: try the next candidate
    }
  }
  return 'en'
}
