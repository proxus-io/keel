import { afterEach, describe, expect, it } from 'vitest'
import { KeelClient, sessionMetaCache } from '../src/api/client'
import { createFormatter, formatGroupKey, formatValue } from '../src/format'
import { interpolate, localeName, matchUiLocale, registerMessages, setI18n, t } from '../src/i18n/i18n'
import { en } from '../src/i18n/messages.en'
import { tr } from '../src/i18n/messages.tr'
import { messages } from '../src/schema/metaZod'

afterEach(() => setI18n({ locale: 'en', timeZone: null, requested: null, formatLocale: null }))

describe('i18n', () => {
  it('ships Turkish for every English key, with the same placeholders', () => {
    // `{name}` and plural arguments (`{count, plural, …}`), each argument once.
    const placeholders = (s: string) => [...new Set([...s.matchAll(/\{(\w+)(?:\}|\s*,\s*plural\s*,)/g)].map((m) => m[1]))].sort()
    for (const key of Object.keys(en) as (keyof typeof en)[]) {
      expect(tr[key], key).toBeTruthy()
      expect(placeholders(tr[key]), key).toEqual(placeholders(en[key]))
    }
  })

  it('translates with arguments and falls back region → language → English → key', () => {
    expect(t('detail.savedDetail', { entity: 'Product' })).toBe('Product was saved.')
    setI18n({ locale: 'tr' })
    expect(t('detail.savedDetail', { entity: 'Ürün' })).toBe('Ürün kaydedildi.')
    expect(t('common.cancel')).toBe('Vazgeç')
    setI18n({ locale: 'tr-TR' })
    expect(t('common.cancel')).toBe('Vazgeç')
    registerMessages('tr', { 'app.only': 'Yalnız uygulama' })
    expect(t('app.only')).toBe('Yalnız uygulama')
    expect(t('no.such.key')).toBe('no.such.key')
    expect(interpolate('{a} {b}', { a: 1 })).toBe('1 {b}')
  })

  it('matches UI locales and names them natively', () => {
    expect(matchUiLocale('tr-TR')).toBe('tr')
    expect(matchUiLocale('TR')).toBe('tr')
    expect(matchUiLocale('de-DE')).toBe('en')
    expect(matchUiLocale(undefined)).toBe('en')
    expect(localeName('tr')).toBe('Türkçe')
    expect(localeName('en')).toBe('English')
  })

  it('formats numbers and dates per locale and date-times in the time zone', () => {
    const trIst = createFormatter({ locale: 'tr', timeZone: 'Europe/Istanbul' })
    expect(trIst.number(1234.5, 'decimal', 2)).toBe('1.234,50')
    expect(trIst.number(1234567, 'int32')).toBe('1.234.567')
    expect(trIst.date('2026-12-05')).toBe('5 Ara 2026')
    expect(trIst.dateTime('2026-12-05T21:30:00Z')).toBe('6 Ara 2026 00:30')
    const enUtc = createFormatter({ locale: 'en', timeZone: 'UTC' })
    expect(enUtc.number(1234.5, 'decimal', 2)).toBe('1,234.50')
    expect(enUtc.dateTime('2026-12-05T21:30:00Z')).toBe('Dec 5, 2026, 9:30 PM')
    setI18n({ locale: 'tr' })
    expect(formatValue(true, 'boolean')).toBe('Evet')
    expect(formatGroupKey(null, 'string')).toBe('(boş)')
    expect(formatValue(1234.5, 'double')).toBe('1.234,5')
  })

  it('validation messages follow the current locale', () => {
    expect(messages.required).toBe('Required')
    setI18n({ locale: 'tr' })
    expect(messages.required).toBe('Zorunlu')
    expect(messages.maxLength(5)).toBe('En fazla 5 karakter')
  })

  it('client sends X-Keel-Locale only for a chosen locale and caches meta per locale', async () => {
    const seen: (string | null)[] = []
    const store = new Map<string, string>()
    Object.assign(globalThis, {
      sessionStorage: { getItem: (k: string) => store.get(k) ?? null, setItem: (k: string, v: string) => store.set(k, v) },
    })
    let chosen: string | undefined
    const fetch = async (_url: string, init?: RequestInit) => {
      const headers = init?.headers as Record<string, string>
      seen.push(headers['X-Keel-Locale'] ?? null)
      const locale = headers['X-Keel-Locale'] ?? 'en'
      return new Response(JSON.stringify({ roles: [], administrative: false, navigation: [], entities: [], locale }), {
        status: 200,
        headers: { 'Content-Type': 'application/json', ETag: `"${locale}"` },
      })
    }
    const client = new KeelClient({ baseUrl: '/api', fetch: fetch as typeof globalThis.fetch, getLocale: () => chosen, metaCache: sessionMetaCache('u1') })
    expect((await client.meta()).locale).toBe('en')
    chosen = 'tr'
    expect((await client.meta()).locale).toBe('tr')
    expect(seen).toEqual([null, 'tr'])
    expect([...store.keys()].sort()).toEqual(['keel.meta:u1', 'keel.meta:u1:tr'])
    expect(client.metaETag).toBe('"tr"')
  })
})
