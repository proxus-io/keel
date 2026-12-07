import { describe, expect, it } from 'vitest'
import { formatMessage, pluralCategory } from '../src/i18n/messageFormat'
import { en } from '../src/i18n/messages.en'
import { tr } from '../src/i18n/messages.tr'
import { setI18n, t } from '../src/i18n/i18n'

describe('message format: numbers and plurals', () => {
  it('formats number placeholders with the formatting locale', () => {
    expect(formatMessage('{count} rows', { count: 50000 }, 'en', 'de-DE')).toBe('50.000 rows')
    expect(formatMessage('{count} rows', { count: 50000 }, 'en', 'en-US')).toBe('50,000 rows')
    expect(formatMessage('{name}', { name: '1234' }, 'en', 'de-DE')).toBe('1234')
    expect(formatMessage('{missing}', { x: 1 }, 'en', 'en')).toBe('{missing}')
  })

  it('selects plural branches by the UI language', () => {
    const rows = en['list.rowsCount']
    expect(formatMessage(rows, { count: 1 }, 'en', 'en-US')).toBe('1 row')
    expect(formatMessage(rows, { count: 0 }, 'en', 'en-US')).toBe('0 rows')
    expect(formatMessage(rows, { count: 1234 }, 'en', 'de-DE')).toBe('1.234 rows')
    expect(formatMessage('{n, plural, =0{none} one{# item} other{# items with {name}}}', { n: 0, name: 'x' }, 'en', 'en')).toBe('none')
    expect(formatMessage('{n, plural, =0{none} one{# item} other{# items with {name}}}', { n: 3, name: 'x' }, 'en', 'en')).toBe('3 items with x')
    expect(pluralCategory(1, 'en')).toBe('one')
    expect(pluralCategory(2, 'en')).toBe('other')
    expect(pluralCategory(1, 'tr')).toBe('one')
    expect(formatMessage(tr['list.rowsCount'], { count: 1 }, 'tr', 'tr-TR')).toBe('1 satır')
    expect(formatMessage(tr['list.rowsCount'], { count: 2500 }, 'tr', 'tr-TR')).toBe('2.500 satır')
  })

  it('migrated ad-hoc plurals read naturally in English', () => {
    setI18n({ locale: 'en', formatLocale: 'en-US' })
    try {
      expect(t('ai.dropped', { count: 1 })).toBe('1 part of the suggestion cannot be shown in the builder and was left out.')
      expect(t('ai.dropped', { count: 2 })).toBe('2 parts of the suggestion cannot be shown in the builder and were left out.')
      expect(t('list.clearFilters', { count: 1 })).toBe('Clear 1 filter')
      expect(t('common.manyObjectsSelected', { count: 1 })).toBe('1 object selected')
      expect(t('actions.notApplicable', { message: 'No', count: 3 })).toBe('No (3 selected objects not applicable)')
    } finally {
      setI18n({ formatLocale: null })
    }
  })

  it('leaves malformed plural blocks as written', () => {
    expect(formatMessage('{n, plural, one{x}}', { n: 1 }, 'en', 'en')).toBe('{n, plural, one{x}}')
  })
})
