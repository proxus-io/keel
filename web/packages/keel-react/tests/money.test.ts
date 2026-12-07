import { afterEach, describe, expect, it } from 'vitest'
import type { MemberMeta } from '../src/api/types'
import { numberInputFormat } from '../src/editors/localeFormats'
import { formatMemberNumber, formatValue } from '../src/format'
import { registerMessages, setI18n } from '../src/i18n/i18n'
import { currencyOf, isCurrencyCode, setDefaultCurrency } from '../src/money'
import { displayQuantity, setUnitSystem, toImperial, unitLabel } from '../src/unitConversion'

afterEach(() => {
  setI18n({ locale: 'en', timeZone: null, requested: null, formatLocale: null })
  setDefaultCurrency(null)
  setUnitSystem('metric')
})

const m = (over: Partial<MemberMeta>): MemberMeta => ({
  id: 'T.E.V', name: 'V', dataType: 'decimal', caption: 'V', order: 0, required: false, nullable: true, filterable: true,
  sortable: true, groupable: true, canRead: true, canWrite: true, canCreate: true, scale: 2, ...over,
} as MemberMeta)

describe('row and organization currency', () => {
  const amount = m({ format: 'currency', currencyMember: 'Code' })

  it('formats each row in its own currency; unknown or missing codes are plain numbers', () => {
    setI18n({ formatLocale: 'en-US' })
    expect(formatValue(1234.5, 'decimal', amount, { Code: 'EUR' })).toBe('€1,234.50')
    expect(formatValue(1234.5, 'decimal', amount, { Code: 'USD' })).toBe('$1,234.50')
    expect(formatValue(1234, 'decimal', amount, { Code: 'JPY' })).toBe('¥1,234')
    expect(formatValue(1234.5, 'decimal', amount, { Code: 'eur' })).toBe('1,234.50')
    expect(formatValue(1234.5, 'decimal', amount, { Code: null })).toBe('1,234.50')
    // Without its row (footer sums over mixed currencies) never the organization's currency.
    setDefaultCurrency('TRY')
    expect(formatValue(1234.5, 'decimal', amount)).toBe('1,234.50')
  })

  it('uses the organization default for `currency` members without a row currency, and fixed codes always', () => {
    setI18n({ formatLocale: 'tr-TR' })
    const fee = m({ format: 'currency' })
    expect(formatMemberNumber(10, 'decimal', fee)).toBe('10,00')
    setDefaultCurrency('TRY')
    expect(formatMemberNumber(10, 'decimal', fee)).toBe('₺10,00')
    expect(currencyOf(m({ format: 'currency:EUR' }), { Code: 'USD' })).toBe('EUR')
    setDefaultCurrency('nope')
    expect(currencyOf(fee)).toBeNull()
  })

  it('gives the editor the row currency sign', () => {
    expect(numberInputFormat(amount, 'de-DE', { Code: 'EUR' })).toMatchObject({ suffix: '\u00a0€', currency: 'EUR', decimalScale: 2 })
    expect(numberInputFormat(amount, 'en-US', { Code: 'USD' })).toMatchObject({ prefix: '$', currency: 'USD' })
    expect(numberInputFormat(amount, 'en-US', null).currency).toBeUndefined()
  })

  it('accepts ISO 4217 shaped codes only', () => {
    expect(isCurrencyCode('EUR')).toBe(true)
    expect(isCurrencyCode('EURO')).toBe(false)
    expect(isCurrencyCode(42)).toBe(false)
  })
})

describe('units', () => {
  it('converts the embedded table exactly', () => {
    expect(toImperial(0, 'Cel')?.value).toBe(32)
    expect(toImperial(100, 'Cel')?.value).toBeCloseTo(212, 10)
    expect(toImperial(1, 'bar')?.value).toBeCloseTo(14.5038, 4)
    expect(toImperial(1, 'kg')?.value).toBeCloseTo(2.20462, 5)
    expect(toImperial(25.4, 'mm')?.value).toBeCloseTo(1, 12)
    expect(toImperial(1, 'L')?.symbol).toBe('gal')
    expect(toImperial(1, 'm3/h')?.value).toBeCloseTo(0.588578, 5)
    expect(toImperial(1, 'Hz')).toBeNull()
  })

  it('converts opted-in members for imperial users only; editors keep the stored unit', () => {
    setI18n({ formatLocale: 'en-US' })
    const temp = m({ dataType: 'double', unit: '°C', convertUnits: true, quantity: { ucum: 'Cel' } })
    expect(formatMemberNumber(21.5, 'double', temp)).toBe('21.5 °C')
    setUnitSystem('imperial')
    expect(formatMemberNumber(21.5, 'double', temp)).toBe('70.7 °F')
    expect(formatMemberNumber(21.5, 'double', { ...temp, convertUnits: false })).toBe('21.5 °C')
    expect(displayQuantity(1, { unit: 'bar', convertUnits: true, quantity: { ucum: 'bar' } }).unit).toBe('psi')
    expect(numberInputFormat(temp, 'en-US').suffix).toBe(' °C')
  })

  it('translates unit symbols through unit:{symbol}', () => {
    registerMessages('tr', { 'unit:pcs': 'adet' })
    setI18n({ locale: 'tr' })
    expect(unitLabel('pcs')).toBe('adet')
    expect(unitLabel('°C')).toBe('°C')
    setI18n({ locale: 'tr', formatLocale: 'tr-TR' })
    expect(formatMemberNumber(3, 'int32', m({ dataType: 'int32', unit: 'pcs' }))).toBe('3 adet')
  })
})
