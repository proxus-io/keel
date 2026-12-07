import { describe, expect, it } from 'vitest'
import {
  builtInSettings,
  isValidSetting,
  nextUserLayer,
  resolveSetting,
  resolveSettings,
  SETTING_KEYS,
  tenantLayerOf,
  uiSettingsOf,
  withEarlyChanges,
  type SettingEntry,
  type SettingsDocument,
} from '../src/settings/settings'

const entry = (key: string, extra: Partial<SettingEntry> = {}): SettingEntry => {
  const base = builtInSettings(['en', 'tr']).find((e) => e.key === key)!
  return { ...base, ...extra }
}

describe('settings resolution', () => {
  it('layers user over organization over app over built-in default', () => {
    const e = entry(SETTING_KEYS.viewStrategy)
    expect(resolveSetting(e, { server: true })).toEqual({ value: 'single', source: 'default', locked: false })
    expect(resolveSetting({ ...e, app: 'tabs' }, { server: true }).source).toBe('app')
    expect(resolveSetting(e, { server: true, defaults: { [e.key]: 'tabs' } })).toMatchObject({ value: 'tabs', source: 'app' })
    expect(resolveSetting({ ...e, tenant: 'tabs', app: 'single' }, { server: true })).toMatchObject({ value: 'tabs', source: 'tenant' })
    expect(resolveSetting({ ...e, tenant: 'tabs', user: 'single' }, { server: true })).toMatchObject({ value: 'single', source: 'user' })
  })

  it('lets a locked organization value win over the user', () => {
    const e = entry(SETTING_KEYS.viewStrategy, { tenant: 'tabs', user: 'single', locked: true })
    expect(resolveSetting(e, { server: true })).toEqual({ value: 'tabs', source: 'tenant', locked: true })
    // A lock without an organization value pins the app default.
    expect(resolveSetting({ ...e, tenant: null, app: 'single' }, { server: true })).toEqual({ value: 'single', source: 'app', locked: true })
  })

  it('lets values the app forces win over everything', () => {
    const e = entry(SETTING_KEYS.viewStrategy, { tenant: 'tabs', locked: true, user: 'tabs' })
    expect(resolveSetting(e, { server: true, force: { [e.key]: 'single' } })).toEqual({ value: 'single', source: 'force', locked: true })
  })

  it('uses device values while the server keeps none', () => {
    const e = entry(SETTING_KEYS.maxTabs, { user: 20 })
    expect(resolveSetting(e, { server: false, local: { [e.key]: 5 } })).toEqual({ value: 5, source: 'device', locked: false })
    expect(resolveSetting(e, { server: true, local: { [e.key]: 5 } })).toMatchObject({ value: 20, source: 'user' })
  })

  it('skips invalid values in any layer', () => {
    const e = entry(SETTING_KEYS.maxTabs, { user: 999, tenant: 'x' as never })
    expect(resolveSetting(e, { server: true, defaults: { [e.key]: 1 } })).toMatchObject({ value: 10, source: 'default' })
    expect(resolveSetting(entry(SETTING_KEYS.detailOpenMode), { server: true, force: { [SETTING_KEYS.detailOpenMode]: 'popup' } }).source).toBe('default')
  })

  it('validates by type', () => {
    expect(isValidSetting(entry(SETTING_KEYS.pageSize), 50)).toBe(true)
    expect(isValidSetting(entry(SETTING_KEYS.pageSize), 50.5)).toBe(false)
    expect(isValidSetting(entry(SETTING_KEYS.pageSize), 10)).toBe(false)
    expect(isValidSetting(entry(SETTING_KEYS.theme), 'ocean-blue')).toBe(true)
    expect(isValidSetting(entry(SETTING_KEYS.theme), 'Ocean Blue')).toBe(false)
    expect(isValidSetting(entry(SETTING_KEYS.locale), 'tr')).toBe(true)
    expect(isValidSetting(entry(SETTING_KEYS.locale), 'xx')).toBe(false)
    expect(isValidSetting(entry(SETTING_KEYS.viewStrategy), null)).toBe(true)
  })

  it('maps resolved values to typed UI settings', () => {
    const entries = builtInSettings(['en'])
    expect(uiSettingsOf(resolveSettings(entries, { server: true }))).toEqual({
      viewStrategy: 'single',
      detailOpenMode: 'page',
      maxTabs: 10,
      pageSize: 200,
      theme: null,
      colorScheme: null,
      locale: null,
      trendRange: 'chart',
      trendLivePoll: 15,
      seriesStale: 300,
      startPage: 'home',
    })
    const ui = uiSettingsOf(resolveSettings(entries, { server: false, local: { 'ui.viewStrategy': 'tabs', 'ui.detailOpenMode': 'split', 'list.pageSize': 50 } }))
    expect(ui).toMatchObject({ viewStrategy: 'tabs', detailOpenMode: 'split', pageSize: 50 })
  })
})

describe('settings layers', () => {
  it('builds the user layer without locked keys or invalid values', () => {
    const entries = [
      entry(SETTING_KEYS.viewStrategy, { user: 'tabs' }),
      entry(SETTING_KEYS.detailOpenMode, { user: 'drawer', locked: true, tenant: 'page' }),
      entry(SETTING_KEYS.maxTabs, { user: 999 }),
    ]
    expect(nextUserLayer(entries, SETTING_KEYS.maxTabs, 5)).toEqual({ 'ui.viewStrategy': 'tabs', 'ui.maxTabs': 5 })
    expect(nextUserLayer(entries, SETTING_KEYS.viewStrategy, null)).toEqual({})
  })

  it('lets choices made while the settings loaded win over the loaded document (no revert on a slow first load)', () => {
    const loaded = {
      settings: [entry(SETTING_KEYS.theme, { user: 'default' }), entry(SETTING_KEYS.colorScheme, { user: 'dark' }), entry(SETTING_KEYS.viewStrategy, { tenant: 'tabs', locked: true })],
      canEditUser: true,
    } as unknown as SettingsDocument
    const merged = withEarlyChanges(loaded, new Map<string, string>([[SETTING_KEYS.theme, 'fluent'], [SETTING_KEYS.colorScheme, 'light'], [SETTING_KEYS.viewStrategy, 'single']]))
    expect(nextUserLayer(merged.settings, '', null)).toEqual({ 'ui.theme': 'fluent', 'ui.colorScheme': 'light' })
    expect(merged.settings.find((e) => e.key === SETTING_KEYS.viewStrategy)?.user).toBeNull()
    expect(withEarlyChanges(loaded, new Map())).toEqual(loaded)
  })

  it('reads the stored organization layer', () => {
    const entries = [entry(SETTING_KEYS.viewStrategy, { tenant: 'tabs', locked: true }), entry(SETTING_KEYS.maxTabs, { locked: true }), entry(SETTING_KEYS.pageSize)]
    expect(tenantLayerOf(entries)).toEqual({ values: { 'ui.viewStrategy': 'tabs' }, locked: ['ui.viewStrategy', 'ui.maxTabs'] })
  })
})
