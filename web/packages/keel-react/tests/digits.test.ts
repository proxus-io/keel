import { describe, expect, it } from 'vitest'
import { normalizeDigits, parseDateText } from '../src/editors/localeFormats'

describe('non-Latin digits', () => {
  it('normalizes Arabic-Indic, Persian, Devanagari, Thai and fullwidth digits', () => {
    expect(normalizeDigits('٠١٢٣٤٥٦٧٨٩')).toBe('0123456789')
    expect(normalizeDigits('۰۱۲۳۴۵۶۷۸۹')).toBe('0123456789')
    expect(normalizeDigits('१५ ๑๕ １５')).toBe('15 15 15')
    expect(normalizeDigits('abc 12')).toBe('abc 12')
  })

  it('parses typed dates with non-Latin digits and separators', () => {
    expect(parseDateText('١٥/٠٣/٢٠٢٦', 'DD/MM/YYYY')).toBe('2026-03-15')
    expect(parseDateText('۱۴۰۵/۰۱/۱۵', 'YYYY/MM/DD')).toBe('1405-01-15') // the Gregorian fields as typed; no calendar conversion
    expect(parseDateText('٢٠٢٦-٠٣-١٥', 'DD.MM.YYYY')).toBe('2026-03-15') // ISO in every locale
    expect(parseDateText('١٥.٠٣.٢٠٢٦', 'DD.MM.YYYY')).toBe('2026-03-15')
    expect(parseDateText('٣١/٠٢/٢٠٢٦', 'DD/MM/YYYY')).toBeNull()
  })
})
