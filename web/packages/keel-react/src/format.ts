import type { DataType, MemberMeta, Row, Scalar } from './api/types'
import { displayQuantity, unitLabel } from './unitConversion'
import { currentFormatLocale, currentTimeZone, t } from './i18n/i18n'
import { numberFormatSpec } from './editors/localeFormats'

/**
 * Locale- and time-zone-aware formatters. The server sends invariant values (ISO dates, JSON numbers); display formatting
 * happens here with the browser's Intl data, for the formatting locale and viewer time zone set by KeelProvider.
 */
export interface Formatter {
  locale: string
  timeZone: string | undefined
  number: (value: number, dataType: DataType, scale?: number) => string
  dateTime: (iso: string) => string
  date: (date: string) => string
}

export const createFormatter = (options: { locale: string; timeZone?: string }): Formatter => {
  const { locale, timeZone } = options
  const numberFormats = new Map<string, Intl.NumberFormat>()
  const numberFormat = (min: number, max: number) => {
    const key = `${min}:${max}`
    let f = numberFormats.get(key)
    if (!f) {
      f = new Intl.NumberFormat(locale, { minimumFractionDigits: min, maximumFractionDigits: max })
      numberFormats.set(key, f)
    }
    return f
  }
  const dateTimeFormat = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short', timeZone })
  // Dates have no time zone: formatted as the calendar date they are.
  const dateFormat = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeZone: 'UTC' })
  return {
    locale,
    timeZone,
    number: (value, dataType, scale) => {
      switch (dataType) {
        case 'int32':
        case 'int64':
          return numberFormat(0, 0).format(value)
        case 'decimal':
          return numberFormat(Math.min(2, scale ?? 2), scale ?? 4).format(value)
        default:
          return numberFormat(0, 3).format(value)
      }
    },
    dateTime: (iso) => {
      const d = new Date(iso)
      return Number.isNaN(d.getTime()) ? iso : dateTimeFormat.format(d)
    },
    date: (date) => {
      const d = new Date(`${date}T00:00:00Z`)
      return Number.isNaN(d.getTime()) ? date : dateFormat.format(d)
    },
  }
}

let cached: Formatter | null = null

/** The formatter of the current formatting locale (not the UI language) and viewer time zone. */
export const currentFormatter = (): Formatter => {
  const locale = currentFormatLocale()
  const timeZone = currentTimeZone()
  if (!cached || cached.locale !== locale || cached.timeZone !== timeZone) {
    try {
      cached = createFormatter({ locale, timeZone })
    } catch {
      cached = createFormatter({ locale }) // invalid time zone: the browser's
    }
  }
  return cached
}

export const formatNumber = (value: number, dataType: DataType, scale?: number): string => currentFormatter().number(value, dataType, scale)

export const formatDateTime = (iso: string): string => currentFormatter().dateTime(iso)

export const formatDate = (date: string): string => currentFormatter().date(date)
/** Compact GUID for dense cells: first 8 and last 4 hex digits ("a0000000…0006"); the full value goes into a title. */
export const shortGuid = (guid: string): string => (guid.length === 36 ? `${guid.slice(0, 8)}…${guid.slice(-4)}` : guid)

const styledFormats = new Map<string, Intl.NumberFormat>()

type NumberMember = Pick<MemberMeta, 'format' | 'unit' | 'scale'> & Partial<Pick<MemberMeta, 'currencyMember' | 'convertUnits' | 'quantity'>>

/**
 * A number with its member's display format: `percent` (25 → "25%", "%25" in Turkish), a currency ("€1,234.50": `currency:EUR`, or
 * `currency` with the row's / organization's code, see {@link currencyOf}) or the member's unit ("21.5 °C", "70.7 °F" for imperial users
 * of members with `convertUnits`; the symbol through the `unit:{symbol}` catalog key); a plain locale number otherwise.
 */
export const formatMemberNumber = (value: number, dataType: DataType, member?: NumberMember, row?: Row | null): string => {
  const spec = member ? numberFormatSpec(member, row) : null
  const integer = dataType === 'int32' || dataType === 'int64'
  if (spec) {
    const locale = currentFormatLocale()
    const key = `${locale}|${spec.kind === 'currency' ? spec.currency : '%'}|${integer ? 0 : (member?.scale ?? -1)}`
    let f = styledFormats.get(key)
    if (!f) {
      const maxDigits = integer ? 0 : dataType === 'decimal' ? (member?.scale ?? 4) : 3
      f = spec.kind === 'percent'
        ? new Intl.NumberFormat(locale, { style: 'percent', minimumFractionDigits: 0, maximumFractionDigits: maxDigits })
        : new Intl.NumberFormat(locale, { style: 'currency', currency: spec.currency, ...(integer ? { minimumFractionDigits: 0, maximumFractionDigits: 0 } : {}) })
      styledFormats.set(key, f)
    }
    return f.format(spec.kind === 'percent' ? value / 100 : value)
  }
  const shown = displayQuantity(value, member)
  const text = shown.converted ? formatNumber(shown.value, 'double') : formatNumber(value, dataType, member?.scale)
  return shown.unit ? `${text} ${unitLabel(shown.unit)}` : text
}

/** Display text of a member value (list cells, group keys, read-only fields); `row` supplies a row currency. */
export const formatValue = (value: unknown, dataType: DataType, member?: MemberMeta, row?: Row | null): string => {
  if (value === null || value === undefined) return ''
  switch (dataType) {
    case 'int32':
    case 'int64':
    case 'decimal':
    case 'double':
      return typeof value === 'number' ? formatMemberNumber(value, dataType, member, row) : String(value)
    case 'boolean':
      return value ? t('common.yes') : t('common.no')
    case 'enum': {
      const match = member?.enumValues?.find((e) => e.value === value)
      return match?.caption ?? String(value)
    }
    case 'date':
      return formatDate(String(value))
    case 'dateTime':
      return formatDateTime(String(value))
    case 'json':
      return typeof value === 'string' ? value : JSON.stringify(value)
    default:
      return String(value)
  }
}

export const formatGroupKey = (key: Scalar | undefined, dataType: DataType, member?: MemberMeta): string =>
  key === null || key === undefined ? t('common.empty') : formatValue(key, dataType, member)

/** Decimal and group separators of the current formatting locale ("," and "." in tr-TR / de-DE, "." and "’" in de-CH) for number inputs. */
export const numberSeparators = (): { decimal: string; group: string } => {
  const parts = new Intl.NumberFormat(currentFormatLocale()).formatToParts(12345.6)
  return {
    decimal: parts.find((p) => p.type === 'decimal')?.value ?? '.',
    group: parts.find((p) => p.type === 'group')?.value ?? ',',
  }
}
