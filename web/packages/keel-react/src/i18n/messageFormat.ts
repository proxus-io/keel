import type { MessageArgs } from './i18n'

/**
 * The message format of the UI catalogs, a small ICU MessageFormat subset:
 * - `{name}`: the argument; numbers are formatted with the FORMATTING locale ("1.234" in de-DE), strings as given;
 * - `{count, plural, =0{none} one{# row} other{# rows}}`: the branch by `Intl.PluralRules` of the UI LANGUAGE (the language of the
 *   text), exact `=n` matches first, `other` as the fallback; `#` is the formatted count; branches may hold `{name}` placeholders.
 * Unknown names and malformed blocks stay as written.
 */

const numberFormats = new Map<string, Intl.NumberFormat>()
const pluralRules = new Map<string, Intl.PluralRules>()

const numberFormat = (locale: string): Intl.NumberFormat => {
  let f = numberFormats.get(locale)
  if (!f) {
    try {
      f = new Intl.NumberFormat(locale, { maximumFractionDigits: 3 })
    } catch {
      f = new Intl.NumberFormat('en', { maximumFractionDigits: 3 })
    }
    numberFormats.set(locale, f)
  }
  return f
}

/** The plural category of `n` in `language` ("one", "other", "few"…). */
export const pluralCategory = (n: number, language: string): Intl.LDMLPluralRule => {
  let r = pluralRules.get(language)
  if (!r) {
    try {
      r = new Intl.PluralRules(language)
    } catch {
      r = new Intl.PluralRules('en')
    }
    pluralRules.set(language, r)
  }
  return r.select(n)
}

/** Index of the `}` closing the `{` at `open`; -1 when unbalanced. */
const closing = (text: string, open: number): number => {
  let depth = 0
  for (let i = open; i < text.length; i++) {
    if (text[i] === '{') depth++
    else if (text[i] === '}' && --depth === 0) return i
  }
  return -1
}

/** `=0{…} one{…} other{…}` → selector → branch text; null when malformed. */
const branches = (body: string): Map<string, string> | null => {
  const result = new Map<string, string>()
  let i = 0
  while (i < body.length) {
    while (i < body.length && /\s/.test(body[i]!)) i++
    if (i >= body.length) break
    const m = /^(=-?\d+(?:\.\d+)?|[a-z]+)\s*\{/.exec(body.slice(i))
    if (!m) return null
    const open = i + m[0].length - 1
    const end = closing(body, open)
    if (end < 0) return null
    result.set(m[1]!, body.slice(open + 1, end))
    i = end + 1
  }
  return result.has('other') ? result : null
}

export interface FormatContext {
  language: string
  formatLocale: string
}

const render = (template: string, args: MessageArgs, ctx: FormatContext, hash: string | null): string => {
  let out = ''
  let i = 0
  while (i < template.length) {
    const c = template[i]!
    if (c === '#' && hash !== null) {
      out += hash
      i++
      continue
    }
    if (c !== '{') {
      out += c
      i++
      continue
    }
    const end = closing(template, i)
    if (end < 0) {
      out += template.slice(i)
      break
    }
    const inner = template.slice(i + 1, end)
    const simple = /^\s*(\w+)\s*$/.exec(inner)
    const plural = /^\s*(\w+)\s*,\s*plural\s*,([\s\S]*)$/.exec(inner)
    if (simple && simple[1]! in args) {
      const v = args[simple[1]!]!
      out += typeof v === 'number' ? numberFormat(ctx.formatLocale).format(v) : v
    } else if (plural && plural[1]! in args) {
      const raw = args[plural[1]!]!
      const n = typeof raw === 'number' ? raw : Number(raw)
      const options = branches(plural[2]!)
      if (options && !Number.isNaN(n)) {
        const branch = options.get(`=${n}`) ?? options.get(pluralCategory(n, ctx.language)) ?? options.get('other')!
        out += render(branch, args, ctx, numberFormat(ctx.formatLocale).format(n))
      } else out += template.slice(i, end + 1)
    } else out += template.slice(i, end + 1)
    i = end + 1
  }
  return out
}

/** Formats a catalog text with `args` (see the module comment). */
export const formatMessage = (template: string, args: MessageArgs | undefined, language: string, formatLocale: string): string =>
  args ? render(template, args, { language, formatLocale }, null) : template

/** Replaces `{name}` placeholders and plural blocks (unknown names stay as written); numbers formatted in English. */
export const interpolate = (template: string, args?: MessageArgs, language = 'en', formatLocale = language): string =>
  formatMessage(template, args, language, formatLocale)
