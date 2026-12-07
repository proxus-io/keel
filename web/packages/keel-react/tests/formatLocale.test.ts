import { describe, expect, it } from 'vitest'
import { datePattern, timePattern } from '../src/editors/localeFormats'
import { resolveFormatLocale, resolveWeekStart, weekStartFromTable, weekendOf } from '../src/i18n/locale'
import { dayjsLocaleCandidates } from '../src/i18n/dayjsLocales'
import { createFormatter, numberSeparators } from '../src/format'
import { setI18n } from '../src/i18n/i18n'
import { formatPreview } from '../src/settings/RegionalControls'

describe('formatting locale (separate from the UI language)', () => {
  it('input patterns follow the formatting locale', () => {
    expect(datePattern('de-DE')).toBe('DD.MM.YYYY')
    expect(datePattern('en-GB')).toBe('DD/MM/YYYY')
    expect(datePattern('fr-CH')).toBe('DD.MM.YYYY')
    expect(datePattern('tr-TR')).toBe('DD.MM.YYYY')
    expect(datePattern('en-US')).toBe('MM/DD/YYYY')
    expect(timePattern('de-DE')).toBe('HH:mm')
    expect(timePattern('en-GB')).toBe('HH:mm')
    expect(timePattern('en-US')).toBe('hh:mm A')
  })

  it('week starts: server setting first, then Intl week info, else the CLDR table', () => {
    for (const l of ['de-DE', 'en-GB', 'fr-CH', 'tr-TR']) {
      expect(resolveWeekStart(l)).toBe(1)
      expect(weekStartFromTable(l)).toBe(1)
    }
    expect(resolveWeekStart('en-US')).toBe(0)
    expect(weekStartFromTable('en-US')).toBe(0)
    expect(weekStartFromTable('en')).toBe(0) // likely region US
    expect(weekStartFromTable('ar-EG')).toBe(6)
    expect(resolveWeekStart('en-US', 'mon')).toBe(1)
    expect(resolveWeekStart('de-DE', 'sun')).toBe(0)
    expect(resolveWeekStart('de-DE', 'sat')).toBe(6)
    expect(weekendOf('de-DE')).toEqual([6, 0])
  })

  it('resolves explicit ?? server ?? browser (unless another catalog language was chosen) ?? UI language', () => {
    const catalogs = ['en', 'tr']
    expect(resolveFormatLocale({ explicit: 'de-CH', server: 'en-US', browser: 'tr-TR', uiLanguage: 'en', catalogs })).toBe('de-CH')
    expect(resolveFormatLocale({ server: 'en-GB', browser: 'tr-TR', uiLanguage: 'en', catalogs })).toBe('en-GB')
    // German browser, English UI (no German catalog): German formats.
    expect(resolveFormatLocale({ browser: 'de-DE', uiLanguage: 'en', catalogs })).toBe('de-DE')
    expect(resolveFormatLocale({ browser: 'en-GB', uiLanguage: 'en', catalogs })).toBe('en-GB')
    // Turkish chosen on an en-US browser: Turkish formats.
    expect(resolveFormatLocale({ browser: 'en-US', uiLanguage: 'tr', catalogs })).toBe('tr')
    expect(resolveFormatLocale({ explicit: 'not a tag!', browser: null, uiLanguage: 'tr', catalogs })).toBe('tr')
  })

  it('formatters and number inputs use the formatting locale, not the UI language', () => {
    setI18n({ locale: 'en', formatLocale: 'de-DE', timeZone: 'Europe/Berlin' })
    try {
      expect(numberSeparators()).toEqual({ decimal: ',', group: '.' })
    } finally {
      setI18n({ locale: 'en', formatLocale: null, timeZone: null })
    }
    const f = createFormatter({ locale: 'en-GB', timeZone: 'America/Chicago' })
    expect(f.number(1234567.891, 'double')).toBe('1,234,567.891')
    expect(f.dateTime('2026-12-07T12:00:00Z')).toContain('06:00')
    expect(createFormatter({ locale: 'de-DE', timeZone: 'UTC' }).number(1234.5, 'decimal', 2)).toBe('1.234,50')
  })

  it('previews a date, a time and 1234567.89 per locale', () => {
    expect(formatPreview('de-DE').number).toBe('1.234.567,89')
    expect(formatPreview('en-GB').number).toBe('1,234,567.89')
    expect(formatPreview('tr-TR').pattern).toBe('DD.MM.YYYY HH:mm')
  })

  it('dayjs picker locale: names in the UI language, regional variant from the formats', () => {
    expect(dayjsLocaleCandidates('en', 'en-GB')).toEqual(['en-gb', 'en'])
    expect(dayjsLocaleCandidates('en', 'de-DE')).toEqual(['en'])
    expect(dayjsLocaleCandidates('tr', 'tr-TR')).toEqual(['tr-tr', 'tr'])
  })
})
