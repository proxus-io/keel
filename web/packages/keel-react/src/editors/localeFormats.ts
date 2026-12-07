import type { MemberMeta, Row } from '../api/types'
import { currencyOf } from '../money'
import { unitLabel } from '../unitConversion'

/**
 * Locale-derived input formats of the editors: dayjs patterns of the date / time inputs, a parser for typed dates, and the
 * prefix / suffix of formatted numbers (currency sign, percent sign, unit). All come from the browser's Intl data, so a new
 * UI locale needs no table here. Values on the wire are unchanged (ISO dates, plain numbers).
 */

const dateCache = new Map<string, string>()
const timeCache = new Map<string, string>()

/** CLDR 42+ puts narrow / no-break spaces (U+202F, U+00A0) in patterns; users type a plain space, so literals use one. */
const plainSpaces = (literal: string): string => literal.replace(/[\u00a0\u202f\u2009]/g, ' ')

/** dayjs pattern of a numeric date in `locale`: "DD.MM.YYYY" (tr), "MM/DD/YYYY" (en), "YYYY-MM-DD" (sv). */
export const datePattern = (locale: string): string => {
  let pattern = dateCache.get(locale)
  if (pattern === undefined) {
    const parts = new Intl.DateTimeFormat(locale, { year: 'numeric', month: '2-digit', day: '2-digit', timeZone: 'UTC' })
      .formatToParts(new Date(Date.UTC(2026, 10, 23)))
    pattern = parts
      .map((p) => (p.type === 'year' ? 'YYYY' : p.type === 'month' ? 'MM' : p.type === 'day' ? 'DD' : p.type === 'literal' ? plainSpaces(p.value) : ''))
      .join('')
    dateCache.set(locale, pattern)
  }
  return pattern
}

/** dayjs pattern of hours and minutes in `locale`: "HH:mm" (24-hour locales) or "hh:mm A" (12-hour locales). */
export const timePattern = (locale: string): string => {
  let pattern = timeCache.get(locale)
  if (pattern === undefined) {
    const format = new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit', timeZone: 'UTC' })
    const h12 = format.resolvedOptions().hour12 === true
    pattern = format
      .formatToParts(new Date(Date.UTC(2026, 10, 23, 15, 7)))
      .map((p) => {
        switch (p.type) {
          case 'hour':
            return h12 ? 'hh' : 'HH'
          case 'minute':
            return 'mm'
          case 'dayPeriod':
            return 'A'
          case 'literal':
            return plainSpaces(p.value)
          default:
            return ''
        }
      })
      .join('')
      .trim()
    timeCache.set(locale, pattern)
  }
  return pattern
}

const pad = (n: number, width: number) => String(n).padStart(width, '0')

/** Zero code points of the decimal digit runs users type besides ASCII: Arabic-Indic, Persian (Extended Arabic-Indic), NKo,
 * Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada, Malayalam, Sinhala, Thai, Lao, Tibetan, Myanmar (2),
 * Khmer, Mongolian and fullwidth. */
const DIGIT_ZEROS = [
  0x660, 0x6f0, 0x7c0, 0x966, 0x9e6, 0xa66, 0xae6, 0xb66, 0xbe6, 0xc66, 0xce6, 0xd66, 0xde6, 0xe50, 0xed0, 0xf20, 0x1040, 0x1090,
  0x17e0, 0x1810, 0xff10,
]
const NON_ASCII_DIGIT = new RegExp(`[${DIGIT_ZEROS.map((z) => `\\u${z.toString(16).padStart(4, '0')}-\\u${(z + 9).toString(16).padStart(4, '0')}`).join('')}]`, 'g')

/** Replaces non-Latin decimal digits (`٢٠٢٦`, `۱۵`, `１５`) with ASCII digits; other characters are kept. */
export const normalizeDigits = (text: string): string =>
  text.replace(NON_ASCII_DIGIT, (d) => {
    const cp = d.charCodeAt(0)
    const zero = DIGIT_ZEROS.find((z) => cp >= z && cp <= z + 9)!
    return String(cp - zero)
  })

/**
 * Parses a typed date in the order of `pattern` ("15.03.2026" for "DD.MM.YYYY") to "YYYY-MM-DD"; any non-digit separates fields.
 * Null for incomplete or impossible dates (31.02.2026). ISO input ("2026-03-15") is accepted in every locale. Arabic-Indic,
 * Persian and other non-Latin digits count as digits ({@link normalizeDigits}).
 */
export const parseDateText = (text: string, pattern: string): string | null => {
  const trimmed = normalizeDigits(text).trim()
  const iso = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(trimmed)
  const order = iso ? ['YYYY', 'MM', 'DD'] : (pattern.match(/YYYY|MM|DD/g) ?? [])
  const fields = iso ? iso.slice(1) : trimmed.split(/\D+/).filter((s) => s.length > 0)
  if (order.length !== 3 || fields.length !== 3) return null
  let year = 0
  let month = 0
  let day = 0
  for (let i = 0; i < 3; i++) {
    const value = Number(fields[i])
    if (order[i] === 'YYYY') {
      if ((fields[i] ?? '').length !== 4) return null
      year = value
    } else if (order[i] === 'MM') month = value
    else day = value
  }
  const d = new Date(Date.UTC(year, month - 1, day))
  if (d.getUTCFullYear() !== year || d.getUTCMonth() !== month - 1 || d.getUTCDate() !== day) return null
  return `${pad(year, 4)}-${pad(month, 2)}-${pad(day, 2)}`
}

/** A numeric member's `format`: `percent`, `currency:XXX` or `currency` (the row's or organization's code; anything else is a plain number). */
export type NumberFormatSpec = { kind: 'percent' } | { kind: 'currency'; currency: string } | null

/** The format of `member`'s values; `row` supplies a row currency (`currencyMember`), see {@link currencyOf}. */
export const numberFormatSpec = (member: Pick<MemberMeta, 'format' | 'currencyMember'>, row?: Row | null): NumberFormatSpec => {
  if (member.format === 'percent') return { kind: 'percent' }
  const currency = currencyOf(member, row)
  return currency ? { kind: 'currency', currency } : null
}

const affixCache = new Map<string, { prefix: string; suffix: string; digits: number }>()

/** Text before and after the digits of a percent or currency value in `locale` ("%" before in tr, "€" or " €" by locale). */
export const formatAffixes = (locale: string, spec: Exclude<NumberFormatSpec, null>): { prefix: string; suffix: string; digits: number } => {
  const key = `${locale}|${spec.kind === 'currency' ? spec.currency : '%'}`
  let affixes = affixCache.get(key)
  if (affixes === undefined) {
    const format = spec.kind === 'percent'
      ? new Intl.NumberFormat(locale, { style: 'percent' })
      : new Intl.NumberFormat(locale, { style: 'currency', currency: spec.currency })
    const parts = format.formatToParts(spec.kind === 'percent' ? 0.25 : 1)
    const first = parts.findIndex((p) => p.type === 'integer')
    const last = parts.length - 1 - [...parts].reverse().findIndex((p) => p.type === 'integer' || p.type === 'fraction')
    const text = (from: number, to: number) => parts.slice(from, to).filter((p) => p.type !== 'minusSign').map((p) => p.value).join('')
    affixes = {
      prefix: text(0, first),
      suffix: text(last + 1, parts.length),
      digits: spec.kind === 'percent' ? 0 : (format.resolvedOptions().maximumFractionDigits ?? 2),
    }
    affixCache.set(key, affixes)
  }
  return affixes
}

const isInteger = (member: Pick<MemberMeta, 'dataType'>) => member.dataType === 'int32' || member.dataType === 'int64'

/** NumberInput display props of a member: prefix / suffix (format sign or unit) and decimal places. */
export const numberInputFormat = (
  member: Pick<MemberMeta, 'dataType' | 'scale' | 'format' | 'unit' | 'currencyMember'>,
  locale: string,
  row?: Row | null,
): { prefix?: string; suffix?: string; decimalScale?: number; fixedDecimalScale?: boolean; currency?: string } => {
  const integer = isInteger(member)
  const scale = integer ? 0 : member.dataType === 'decimal' ? (member.scale ?? 4) : undefined
  const spec = numberFormatSpec(member, row)
  if (spec) {
    const { prefix, suffix, digits } = formatAffixes(locale, spec)
    if (spec.kind === 'currency') {
      const places = integer ? 0 : Math.min(digits, scale ?? digits)
      return { prefix: prefix || undefined, suffix: suffix || undefined, decimalScale: places, fixedDecimalScale: places > 0, currency: spec.currency }
    }
    return { prefix: prefix || undefined, suffix: suffix || undefined, decimalScale: scale }
  }
  return { suffix: member.unit ? ` ${unitLabel(member.unit)}` : undefined, decimalScale: scale }
}

/** Spin step of a numeric member: 1 for integers, percent and whole-number decimals, else one unit of the first decimal place. */
export const numberStep = (member: Pick<MemberMeta, 'dataType' | 'scale' | 'format'>): number => {
  if (isInteger(member) || member.format === 'percent' || member.scale === 0) return 1
  return member.format?.startsWith('currency:') ? 1 : 0.1
}
