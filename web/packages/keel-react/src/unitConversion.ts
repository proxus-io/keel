import type { MemberMeta } from './api/types'
import { t } from './i18n/i18n'

/** Display unit system (`ui.unitSystem`): `metric` shows values as stored, `imperial` converts members that opt in. */
export type UnitSystem = 'metric' | 'imperial'

let unitSystem: UnitSystem = 'metric'

export const setUnitSystem = (next: string | null | undefined): void => {
  unitSystem = next === 'imperial' ? 'imperial' : 'metric'
}

export const currentUnitSystem = (): UnitSystem => unitSystem

interface Conversion {
  /** Imperial / US customary UCUM code. */
  ucum: string
  /** Display symbol of the imperial unit. */
  symbol: string
  factor: number
  offset?: number
}

/**
 * Metric UCUM code → imperial display unit: length, mass, temperature, pressure, volume and flow (exact definitions: 1 in = 25.4 mm,
 * 1 lb = 0.45359237 kg, 1 psi = 6894.757293168 Pa, 1 US gal = 3.785411784 L). Mirrors the generator's list (KEEL080).
 */
const table: Record<string, Conversion> = {
  mm: { ucum: '[in_i]', symbol: 'in', factor: 1 / 25.4 },
  cm: { ucum: '[in_i]', symbol: 'in', factor: 1 / 2.54 },
  m: { ucum: '[ft_i]', symbol: 'ft', factor: 1 / 0.3048 },
  km: { ucum: '[mi_i]', symbol: 'mi', factor: 1 / 1.609344 },
  g: { ucum: '[oz_av]', symbol: 'oz', factor: 1 / 28.349523125 },
  kg: { ucum: '[lb_av]', symbol: 'lb', factor: 1 / 0.45359237 },
  Cel: { ucum: '[degF]', symbol: '°F', factor: 9 / 5, offset: 32 },
  bar: { ucum: '[psi]', symbol: 'psi', factor: 100000 / 6894.757293168 },
  mbar: { ucum: '[psi]', symbol: 'psi', factor: 100 / 6894.757293168 },
  kPa: { ucum: '[psi]', symbol: 'psi', factor: 1000 / 6894.757293168 },
  Pa: { ucum: '[psi]', symbol: 'psi', factor: 1 / 6894.757293168 },
  L: { ucum: '[gal_us]', symbol: 'gal', factor: 1 / 3.785411784 },
  l: { ucum: '[gal_us]', symbol: 'gal', factor: 1 / 3.785411784 },
  mL: { ucum: '[foz_us]', symbol: 'fl oz', factor: 1 / 29.5735295625 },
  ml: { ucum: '[foz_us]', symbol: 'fl oz', factor: 1 / 29.5735295625 },
  m3: { ucum: '[cft_i]', symbol: 'ft³', factor: 1 / 0.028316846592 },
  'L/min': { ucum: '[gal_us]/min', symbol: 'gal/min', factor: 1 / 3.785411784 },
  'l/min': { ucum: '[gal_us]/min', symbol: 'gal/min', factor: 1 / 3.785411784 },
  'm3/h': { ucum: '[cft_i]/min', symbol: 'ft³/min', factor: 1 / 0.028316846592 / 60 },
}

/** The imperial value and symbol of `value` in metric unit `ucum`, or null when the code has no conversion. */
export const toImperial = (value: number, ucum: string | undefined): { value: number; symbol: string; ucum: string } | null => {
  const c = ucum ? table[ucum] : undefined
  return c ? { value: value * c.factor + (c.offset ?? 0), symbol: c.symbol, ucum: c.ucum } : null
}

/**
 * The value and unit symbol a member is shown with: converted for members with `convertUnits` while the unit system is imperial, else
 * as stored with its declared unit. Editors and filters always use the stored unit.
 */
export const displayQuantity = (
  value: number,
  member: Pick<MemberMeta, 'unit' | 'convertUnits' | 'quantity'> | undefined,
): { value: number; unit: string | undefined; converted: boolean } => {
  if (member?.convertUnits && unitSystem === 'imperial') {
    const c = toImperial(value, member.quantity?.ucum)
    if (c) return { value: c.value, unit: c.symbol, converted: true }
  }
  return { value, unit: member?.unit, converted: false }
}

/** The UI text of a unit symbol: the catalog's `unit:{symbol}` (e.g. a translated "pcs"), else the symbol itself. */
export const unitLabel = (symbol: string): string => {
  const key = `unit:${symbol}`
  const text = t(key)
  return text === key ? symbol : text
}
