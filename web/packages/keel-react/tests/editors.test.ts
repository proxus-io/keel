import { afterEach, describe, expect, it } from 'vitest'
import type { MemberMeta } from '../src/api/types'
import { SpinNumberEditor } from '../src/editors/basic'
import { choiceKey, choiceOptions, choiceValue, RadioChoiceEditor, SegmentedChoiceEditor } from '../src/editors/choice'
import { ColorEditor, PasswordEditor, RatingEditor } from '../src/editors/extra'
import { datePattern, formatAffixes, numberFormatSpec, numberInputFormat, numberStep, parseDateText, timePattern } from '../src/editors/localeFormats'
import { formatMemberNumber, formatValue } from '../src/format'
import { setI18n } from '../src/i18n/i18n'
import { createDefaultRegistry } from '../src/registry/defaults'
import { emptyFormValue, fromFormValue, toFormValue } from '../src/schema/formValues'
import { memberSchema } from '../src/schema/metaZod'

afterEach(() => setI18n({ locale: 'en', timeZone: null, requested: null }))

const m = (over: Partial<MemberMeta>): MemberMeta => ({
  id: 'Test.E.V', name: 'V', dataType: 'double', caption: 'V', order: 0, required: false, nullable: false,
  filterable: true, sortable: true, groupable: true, canRead: true, canWrite: true, canCreate: true, ...over,
})

const status = m({
  dataType: 'enum', nullable: true,
  enumValues: [{ name: 'Low', value: 0, caption: 'Low' }, { name: 'High', value: 1, caption: 'High' }],
})

describe('locale date formats', () => {
  it('derives numeric date and time patterns from the locale', () => {
    expect(datePattern('tr')).toBe('DD.MM.YYYY')
    expect(datePattern('en')).toBe('MM/DD/YYYY')
    expect(datePattern('en-GB')).toBe('DD/MM/YYYY')
    expect(timePattern('tr')).toBe('HH:mm')
    expect(timePattern('en')).toBe('hh:mm A') // plain space even where CLDR uses U+202F
    expect(datePattern('fr-CH')).not.toMatch(/[\u00a0\u202f]/)
  })

  it('parses typed dates in the pattern order and rejects impossible or partial ones', () => {
    expect(parseDateText('15.03.2026', 'DD.MM.YYYY')).toBe('2026-03-15')
    expect(parseDateText('5.3.2026', 'DD.MM.YYYY')).toBe('2026-03-05')
    expect(parseDateText('03/15/2026', 'MM/DD/YYYY')).toBe('2026-03-15')
    expect(parseDateText('2026-03-15', 'DD.MM.YYYY')).toBe('2026-03-15')
    expect(parseDateText('31.02.2026', 'DD.MM.YYYY')).toBeNull()
    expect(parseDateText('15.03.20', 'DD.MM.YYYY')).toBeNull()
    expect(parseDateText('15.03', 'DD.MM.YYYY')).toBeNull()
    expect(parseDateText('', 'DD.MM.YYYY')).toBeNull()
  })
})

describe('number formats', () => {
  it('parses the member format hint', () => {
    expect(numberFormatSpec({ format: 'percent' })).toEqual({ kind: 'percent' })
    expect(numberFormatSpec({ format: 'currency:EUR' })).toEqual({ kind: 'currency', currency: 'EUR' })
    expect(numberFormatSpec({ format: 'currency:eur' })).toBeNull()
    expect(numberFormatSpec({})).toBeNull()
  })

  it('places percent and currency signs where the locale does', () => {
    expect(formatAffixes('en', { kind: 'percent' })).toMatchObject({ prefix: '', suffix: '%' })
    expect(formatAffixes('tr', { kind: 'percent' })).toMatchObject({ prefix: '%', suffix: '' })
    expect(formatAffixes('en', { kind: 'currency', currency: 'EUR' })).toEqual({ prefix: '€', suffix: '', digits: 2 })
    expect(formatAffixes('de', { kind: 'currency', currency: 'EUR' })).toEqual({ prefix: '', suffix: ' €', digits: 2 })
    expect(formatAffixes('en', { kind: 'currency', currency: 'JPY' }).digits).toBe(0)
  })

  it('builds NumberInput props from format, unit and scale', () => {
    expect(numberInputFormat(m({ unit: '°C' }), 'en')).toEqual({ suffix: ' °C', decimalScale: undefined })
    expect(numberInputFormat(m({ dataType: 'decimal', scale: 4, format: 'currency:EUR' }), 'en'))
      .toEqual({ prefix: '€', suffix: undefined, decimalScale: 2, fixedDecimalScale: true, currency: 'EUR' })
    expect(numberInputFormat(m({ dataType: 'int32', format: 'currency:EUR' }), 'en'))
      .toEqual({ prefix: '€', suffix: undefined, decimalScale: 0, fixedDecimalScale: false, currency: 'EUR' })
    expect(numberInputFormat(m({ dataType: 'decimal', scale: 1, format: 'percent' }), 'tr'))
      .toEqual({ prefix: '%', suffix: undefined, decimalScale: 1 })
    expect(numberStep(m({ dataType: 'int32' }))).toBe(1)
    expect(numberStep(m({ dataType: 'double' }))).toBe(0.1)
    expect(numberStep(m({ dataType: 'decimal', format: 'percent' }))).toBe(1)
  })

  it('formats display values with the member format or unit', () => {
    expect(formatMemberNumber(1234.5, 'decimal', m({ dataType: 'decimal', scale: 2, format: 'currency:EUR' }))).toBe('€1,234.50')
    expect(formatMemberNumber(25, 'double', m({ format: 'percent' }))).toBe('25%')
    expect(formatValue(21.5, 'double', m({ unit: '°C' }))).toBe('21.5 °C')
    expect(formatValue(1234, 'int32', m({ dataType: 'int32' }))).toBe('1,234')
    setI18n({ locale: 'tr' })
    expect(formatMemberNumber(12.5, 'double', m({ format: 'percent' }))).toBe('%12,5')
    expect(formatMemberNumber(1234.5, 'decimal', m({ dataType: 'decimal', scale: 2, format: 'currency:EUR' }))).toBe('€1.234,50')
  })
})

describe('choice editors', () => {
  it('lists enum values or Yes / No, plus (empty) for nullable members', () => {
    expect(choiceOptions(status).map((o) => o.value)).toEqual(['0', '1', ''])
    expect(choiceOptions(m({ dataType: 'boolean' }))).toEqual([{ value: 'true', label: 'Yes' }, { value: 'false', label: 'No' }])
    setI18n({ locale: 'tr' })
    expect(choiceOptions(m({ dataType: 'boolean', nullable: true })).map((o) => o.label)).toEqual(['Evet', 'Hayır', '(boş)'])
  })

  it('maps option keys to form values and back', () => {
    const bool = m({ dataType: 'boolean', nullable: true })
    expect(choiceKey(null)).toBe('')
    expect(choiceKey(false)).toBe('false')
    expect(choiceValue(bool, 'false')).toBe(false)
    expect(choiceValue(bool, '')).toBeNull()
    expect(choiceValue(status, '1')).toBe(1)
  })

  it('registers the optional editors as default aliases', () => {
    const registry = createDefaultRegistry()
    const alias = (editorAlias: string, dataType: MemberMeta['dataType'] = 'string') => registry.editorFor(m({ dataType, editorAlias }))
    expect(alias('radio', 'enum')).toBe(RadioChoiceEditor)
    expect(alias('segmented', 'enum')).toBe(SegmentedChoiceEditor)
    expect(alias('spin', 'double')).toBe(SpinNumberEditor)
    expect(alias('rating', 'int32')).toBe(RatingEditor)
    expect(alias('color')).toBe(ColorEditor)
    expect(alias('password')).toBe(PasswordEditor)
  })
})

describe('nullable booleans', () => {
  const nullableBool = m({ dataType: 'boolean', nullable: true })
  const plainBool = m({ dataType: 'boolean' })

  it('keep null in the form instead of turning it into false', () => {
    expect(emptyFormValue(nullableBool)).toBeNull()
    expect(toFormValue(nullableBool, null)).toBeNull()
    expect(toFormValue(nullableBool, false)).toBe(false)
    expect(fromFormValue(nullableBool, null)).toBeNull()
    expect(emptyFormValue(plainBool)).toBe(false)
  })

  it('validate null only when the member allows it', () => {
    expect(memberSchema(nullableBool).safeParse(null).success).toBe(true)
    expect(memberSchema({ ...nullableBool, required: true }).safeParse(null).success).toBe(false)
    expect(memberSchema({ ...nullableBool, required: true }).safeParse(false).success).toBe(true)
    expect(memberSchema(plainBool).safeParse(null).success).toBe(false)
  })
})
