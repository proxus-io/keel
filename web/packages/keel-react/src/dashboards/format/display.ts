// A field value as shown on a dashboard: mapped text, formatted number with unit, and its color (thresholds, mapping or fixed).

import { formatDateTime } from '../../format'
import { t } from '../../i18n/i18n'
import type { FieldDefaults } from '../model/doc'
import { themeTextColor } from './colors'
import { findMapping, localText, thresholdStep } from './fieldConfig'
import { formatQuantity } from './units'

export interface DisplayValue {
  text: string
  /** Unit symbol after the number. */
  suffix?: string
  /** CSS text color of the value (thresholds / mapping / fixed; readable in both schemes); undefined = the default text color. */
  color?: string
  /** The raw color token (for tinted backgrounds). */
  token?: string
  /** The numeric value (null for text, booleans and missing values). */
  numeric: number | null
  /** True when there was no value (shown as noValue). */
  empty?: boolean
}

/** Text of a missing value: the field's noValue, else an en dash. */
export const noValueText = (config: FieldDefaults): string => config.noValue ?? '–'

/** The color token of a numeric value under a field config (color mode; thresholds are the default when present). */
export const colorTokenOf = (value: number | null, config: FieldDefaults): string | undefined => {
  const mode = config.color?.mode ?? (config.thresholds?.length ? 'thresholds' : 'palette')
  if (mode === 'fixed') return config.color?.fixed
  if (mode === 'thresholds') return thresholdStep(value, config.thresholds)?.color
  return undefined
}

/** Formats one value: mappings first (text / color), then numbers (unit, decimals, threshold color), booleans and text. */
export const formatDisplay = (value: unknown, config: FieldDefaults, options: { compact?: boolean; fieldType?: string } = {}): DisplayValue => {
  const mapping = findMapping(value, config.mappings)
  const numeric = typeof value === 'number' && Number.isFinite(value) ? value : null
  if (mapping) {
    const token = mapping.color ?? colorTokenOf(numeric, config)
    const text = mapping.text !== undefined ? localText(mapping.text) : null
    if (text !== null) return { text, color: token ? themeTextColor(token) : undefined, token, numeric }
    if (numeric === null) return { text: String(value), color: token ? themeTextColor(token) : undefined, token, numeric }
  }
  if (value === null || value === undefined || (typeof value === 'number' && Number.isNaN(value))) {
    return { text: noValueText(config), numeric: null, empty: true }
  }
  if (numeric !== null) {
    if (options.fieldType === 'time') return { text: formatDateTime(new Date(numeric).toISOString()), numeric }
    const f = formatQuantity(numeric, { unit: config.unit, decimals: config.decimals, compact: options.compact })
    const token = mapping?.color ?? colorTokenOf(numeric, config)
    return { text: f.text, suffix: f.suffix, color: token ? themeTextColor(token) : undefined, token, numeric }
  }
  if (typeof value === 'boolean') return { text: value ? t('common.yes') : t('common.no'), numeric: null }
  return { text: String(value), numeric: null }
}

/** "12.5 °C": the display text with its unit. */
export const displayText = (d: DisplayValue): string => (d.suffix ? `${d.text} ${d.suffix}` : d.text)
