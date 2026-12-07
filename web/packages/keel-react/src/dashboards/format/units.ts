// Number display of dashboard values: units (UCUM codes, percent, currency, duration), decimals and the viewer's format locale.

import { currentFormatLocale, t } from '../../i18n/i18n'
import { currentDefaultCurrency, isCurrencyCode } from '../../money'
import { currentUnitSystem, toImperial, unitLabel } from '../../unitConversion'

/** Display symbols of common UCUM codes (others are shown as given, through the `unit:{symbol}` catalog). */
const UCUM_SYMBOLS: Record<string, string> = {
  Cel: '°C', '[degF]': '°F', K: 'K', '%': '%', 'kW.h': 'kWh', 'W.h': 'Wh', 'MW.h': 'MWh', m3: 'm³', 'm3/h': 'm³/h', '[psi]': 'psi',
  '[in_i]': 'in', '[ft_i]': 'ft', '[mi_i]': 'mi', '[lb_av]': 'lb', '[oz_av]': 'oz', '[gal_us]': 'gal', '/min': '/min', '{pcs}': 'pcs',
  'km/h': 'km/h', 'm/s': 'm/s', '1/min': 'rpm', '{rpm}': 'rpm', 'dB': 'dB', 'Hz': 'Hz',
}

export const unitSymbol = (unit: string): string => unitLabel(UCUM_SYMBOLS[unit] ?? unit)

const formats = new Map<string, Intl.NumberFormat>()
const numberFormat = (locale: string, options: Intl.NumberFormatOptions): Intl.NumberFormat => {
  const key = `${locale}|${JSON.stringify(options)}`
  let f = formats.get(key)
  if (!f) {
    try {
      f = new Intl.NumberFormat(locale, options)
    } catch {
      f = new Intl.NumberFormat('en', options)
    }
    formats.set(key, f)
  }
  return f
}

/** Fraction digits when the widget sets none: fewer for large magnitudes, up to 3 for small values. */
export const autoDecimals = (value: number): number => {
  const abs = Math.abs(value)
  if (abs === 0 || abs >= 1000) return 0
  if (abs >= 100) return 1
  if (abs >= 1) return 2
  return 3
}

export interface FormattedNumber {
  /** The number with its locale grouping (and the % / currency sign where the locale puts it). */
  text: string
  /** Unit symbol shown after the number (smaller), when not part of `text`. */
  suffix?: string
  /** The value after unit conversion (imperial display). */
  value: number
}

const durationText = (seconds: number, locale: string): string => {
  const sign = seconds < 0 ? '-' : ''
  let s = Math.abs(Math.round(seconds))
  const d = Math.floor(s / 86400)
  s -= d * 86400
  const h = Math.floor(s / 3600)
  s -= h * 3600
  const m = Math.floor(s / 60)
  s -= m * 60
  const n = (v: number) => numberFormat(locale, { maximumFractionDigits: 0 }).format(v)
  const parts: string[] = []
  if (d) parts.push(t('dashview.unit.days', { n: n(d) }))
  if (h) parts.push(t('dashview.unit.hours', { n: n(h) }))
  if (m && !d) parts.push(t('dashview.unit.minutes', { n: n(m) }))
  if (!d && !h && (s || parts.length === 0)) parts.push(t('dashview.unit.seconds', { n: n(s) }))
  return sign + parts.slice(0, 2).join(' ')
}

/**
 * Formats a number for a dashboard: `unit` = "percent" (value in percent, 0–100), "currency" (the organization's currency) or
 * "currency:EUR", "duration" (seconds → "2h 15m"), or a UCUM code (converted for imperial users when convertible, symbol as suffix).
 */
export const formatQuantity = (
  value: number,
  options: { unit?: string; decimals?: number; compact?: boolean; locale?: string } = {},
): FormattedNumber => {
  const locale = options.locale ?? currentFormatLocale()
  const unit = options.unit
  const digits = (v: number) => {
    const d = options.decimals ?? autoDecimals(v)
    return options.decimals !== undefined ? { minimumFractionDigits: d, maximumFractionDigits: d } : { maximumFractionDigits: d }
  }
  const notation = options.compact && Math.abs(value) >= 10_000 ? ({ notation: 'compact', maximumFractionDigits: 1 } as const) : null
  if (unit === 'percent' || unit === '%') {
    return { text: numberFormat(locale, { style: 'percent', ...(notation ?? digits(value)) }).format(value / 100), value }
  }
  if (unit === 'duration' || unit === 's') {
    return unit === 'duration' ? { text: durationText(value, locale), value } : { text: numberFormat(locale, notation ?? digits(value)).format(value), suffix: 's', value }
  }
  if (unit?.startsWith('currency')) {
    const code = unit.length > 9 && unit[8] === ':' ? unit.slice(9) : currentDefaultCurrency()
    if (code && isCurrencyCode(code)) {
      const d = options.decimals
      return { text: numberFormat(locale, { style: 'currency', currency: code, ...(notation ?? (d !== undefined ? { minimumFractionDigits: d, maximumFractionDigits: d } : {})) }).format(value), value }
    }
    return { text: numberFormat(locale, notation ?? digits(value)).format(value), value }
  }
  let shown = value
  let symbol = unit ? unitSymbol(unit) : undefined
  if (unit && currentUnitSystem() === 'imperial') {
    const c = toImperial(value, unit)
    if (c) {
      shown = c.value
      symbol = unitLabel(c.symbol)
    }
  }
  const text = numberFormat(locale, notation ?? digits(shown)).format(shown)
  return symbol ? { text, suffix: symbol, value: shown } : { text, value: shown }
}

/** "12.5 °C" — the number and its unit as one string (tooltips, tables, axis labels). */
export const quantityText = (value: number, options: Parameters<typeof formatQuantity>[1] = {}): string => {
  const f = formatQuantity(value, options)
  return f.suffix ? `${f.text} ${f.suffix}` : f.text
}

/** Signed percent change ("+12.5%", "−3%"), for deltas. */
export const percentChangeText = (change: number, locale: string = currentFormatLocale()): string =>
  numberFormat(locale, { style: 'percent', maximumFractionDigits: 1, signDisplay: 'exceptZero' }).format(change)
