// LocalText helpers of the builder: read the text of the UI language and edit it without losing the other languages.

import type { LocalText } from '../../model/doc'

const language = (tag: string) => tag.split('-')[0]?.toLowerCase() ?? tag

/** The text for `locale`: exact tag, its language, en, then the first one (as the server resolves it). */
export const localText = (text: LocalText | undefined, locale: string): string => {
  if (text === undefined) return ''
  if (typeof text === 'string') return text
  const lang = language(locale)
  return text[locale] ?? text[lang] ?? text.en ?? Object.values(text)[0] ?? ''
}

/**
 * Sets the text of `locale`'s language. A plain string stays plain when it is the only text (single-language dashboards); otherwise the
 * other languages are kept. An empty value removes that language.
 */
export const setLocalText = (text: LocalText | undefined, locale: string, value: string): LocalText => {
  const lang = language(locale)
  if (text === undefined || typeof text === 'string') {
    if (text === undefined || text === '' || lang === 'en') return value
    const next: Record<string, string> = { en: text }
    if (value) next[lang] = value
    return next
  }
  const next = { ...text }
  const key = locale in next ? locale : lang
  if (value) next[key] = value
  else delete next[key]
  const keys = Object.keys(next)
  if (keys.length === 0) return ''
  return next
}
