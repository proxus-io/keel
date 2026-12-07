import { afterEach, describe, expect, it } from 'vitest'
import { setI18n } from '../src/i18n/i18n'
import { setDefaultCurrency } from '../src/money'
import { setUnitSystem } from '../src/unitConversion'
import { themeColor, themeTextColor } from '../src/dashboards/format/colors'
import { displayText, formatDisplay } from '../src/dashboards/format/display'
import { findMapping, localText, resolveFieldConfig, thresholdStep } from '../src/dashboards/format/fieldConfig'
import { autoDecimals, formatQuantity, quantityText } from '../src/dashboards/format/units'
import type { FieldConfig } from '../src/dashboards/model/doc'
import { optionsOf } from '../src/dashboards/widgets/widgetOptions'

afterEach(() => {
  setI18n({ locale: 'en', timeZone: null, requested: null, formatLocale: null })
  setUnitSystem('metric')
  setDefaultCurrency(null)
})

const steps = [{ value: null, color: 'green' }, { value: 80, color: 'orange' }, { value: 95, color: 'red' }]

describe('dashboard field config', () => {
  it('picks the threshold step of a value (base step below the first value)', () => {
    expect(thresholdStep(10, steps)?.color).toBe('green')
    expect(thresholdStep(80, steps)?.color).toBe('orange')
    expect(thresholdStep(99, steps)?.color).toBe('red')
    expect(thresholdStep(99, [steps[2]!, steps[0]!, steps[1]!])?.color).toBe('red')
    expect(thresholdStep(null, steps)?.color).toBe('green')
    expect(thresholdStep(5, undefined)).toBeNull()
  })

  it('maps exact values, booleans and numeric ranges (first match wins)', () => {
    const mappings = [
      { type: 'value' as const, value: '1', text: { en: 'Running', tr: 'Çalışıyor' }, color: 'green' },
      { type: 'value' as const, value: 'true', text: 'On' },
      { type: 'range' as const, from: 2, to: 5, text: 'Setup', color: 'yellow' },
    ]
    expect(findMapping(1, mappings)?.color).toBe('green')
    expect(findMapping(true, mappings)).toMatchObject({ text: 'On' })
    expect(findMapping(3.5, mappings)).toMatchObject({ text: 'Setup' })
    expect(findMapping(7, mappings)).toBeNull()
    expect(localText({ en: 'Running', tr: 'Çalışıyor' }, 'tr-TR')).toBe('Çalışıyor')
    expect(localText({ de: 'Lauf' }, 'tr')).toBe('Lauf')
  })

  it('merges the frame unit, defaults and matching overrides in order', () => {
    const config: FieldConfig = {
      defaults: { decimals: 1, thresholds: steps },
      overrides: [
        { match: { ref: 'A' }, set: { unit: 'Cel' } },
        { match: { field: 'Speed' }, set: { unit: 'km/h', decimals: 0 } },
        { match: { series: 'M2' }, set: { displayName: 'Machine 2' } },
      ],
    }
    expect(resolveFieldConfig(config, { ref: 'B', field: 'Load' }, { unit: '%' })).toMatchObject({ unit: '%', decimals: 1 })
    expect(resolveFieldConfig(config, { ref: 'A', field: 'Speed' })).toMatchObject({ unit: 'km/h', decimals: 0 })
    expect(resolveFieldConfig(config, { ref: 'A', field: 'Temp', series: 'M2' })).toMatchObject({ unit: 'Cel', displayName: 'Machine 2' })
    expect(resolveFieldConfig(config, { ref: 'C', field: 'avg(Speed)' }, { member: 'Speed' })).toMatchObject({ unit: 'km/h' })
  })

  it('fills widget options with defaults and ignores mistyped values', () => {
    const o = optionsOf('timeseries', { options: { style: 'area', lineWidth: 'thick', legend: { mode: 'table' } } })
    expect(o.style).toBe('area')
    expect(o.lineWidth).toBe(2)
    expect(o.legend).toEqual({ mode: 'table', placement: 'bottom', calcs: [] })
    expect(optionsOf('stat', {}).reduce).toBe('last')
  })
})

describe('dashboard value formatting', () => {
  it('formats units, decimals and the locale', () => {
    expect(quantityText(21.456, { unit: 'Cel' })).toBe('21.46 °C')
    expect(quantityText(21.456, { unit: 'Cel', decimals: 1, locale: 'tr-TR' })).toBe('21,5 °C')
    expect(formatQuantity(87.5, { unit: 'percent' }).text).toBe('87.5%')
    expect(formatQuantity(1234567, { decimals: 0 }).text).toBe('1,234,567')
    expect(formatQuantity(1234567, { compact: true }).text).toBe('1.2M')
    expect(formatQuantity(8100, { unit: 'duration' }).text).toBe('2h 15m')
    expect(autoDecimals(0.01234)).toBe(3)
    expect(autoDecimals(4321)).toBe(0)
  })

  it('formats currencies (fixed or the organization currency)', () => {
    expect(formatQuantity(1250.5, { unit: 'currency:EUR', locale: 'en-US' }).text).toBe('€1,250.50')
    setDefaultCurrency('TRY')
    expect(formatQuantity(10, { unit: 'currency', locale: 'tr-TR', decimals: 0 }).text).toBe('₺10')
  })

  it('converts convertible units for imperial viewers', () => {
    setUnitSystem('imperial')
    expect(quantityText(100, { unit: 'Cel', decimals: 0 })).toBe('212 °F')
    expect(quantityText(3, { unit: 'Pcs', decimals: 0 })).toBe('3 Pcs')
  })

  it('applies mappings, thresholds and noValue', () => {
    const config = { unit: 'Cel', thresholds: steps, mappings: [{ type: 'value' as const, value: '-1', text: 'Sensor fault', color: 'grape' }] }
    expect(formatDisplay(96, config)).toMatchObject({ text: '96', suffix: '°C', token: 'red', numeric: 96 })
    expect(formatDisplay(-1, config)).toMatchObject({ text: 'Sensor fault', token: 'grape' })
    expect(formatDisplay(null, { noValue: 'n/a' })).toMatchObject({ text: 'n/a', empty: true })
    expect(formatDisplay(null, {}).text).toBe('–')
    expect(displayText(formatDisplay(50, { ...config, color: { mode: 'fixed', fixed: 'blue' } }))).toBe('50 °C')
    expect(formatDisplay(50, { ...config, color: { mode: 'fixed', fixed: 'blue' } }).token).toBe('blue')
    expect(formatDisplay(true, {}).text).toBe('Yes')
  })

  it('resolves theme color tokens and refuses unsafe CSS', () => {
    expect(themeColor('green')).toBe('var(--mantine-color-green-filled, green)')
    expect(themeColor('red.6')).toBe('var(--mantine-color-red-6, red)')
    expect(themeColor('#ff8800')).toBe('#ff8800')
    expect(themeColor('rgb(10, 20, 30)')).toBe('rgb(10, 20, 30)')
    expect(themeColor('red; background: url(x)', 'X')).toBe('X')
    expect(themeColor('expression(alert(1))', 'X')).toBe('X')
    // Text uses the palette's text variant (readable on the dark surface); shades and CSS colors stay as given.
    expect(themeTextColor('green')).toBe('var(--mantine-color-green-text, green)')
    expect(themeTextColor('red.6')).toBe('var(--mantine-color-red-6, red)')
    expect(formatDisplay(95, { thresholds: [{ value: null, color: 'green' }, { value: 90, color: 'red' }] }).color).toBe('var(--mantine-color-red-text, red)')
  })
})
