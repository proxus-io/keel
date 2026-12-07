import { ifMatch, type KeelClient } from '../api/client'
import { isValidLocaleTag } from '../i18n/locale'
import { isValidTimeZone } from '../i18n/zone'

/** A setting value: a token, a whole number or a flag; null = not set. */
export type SettingValue = string | number | boolean | null

/** `timeZone`: an IANA zone id; `locale`: a BCP-47 tag (both validated by the server). */
export type SettingType = 'choice' | 'token' | 'int' | 'bool' | 'timeZone' | 'locale'

/** Where an effective value comes from (`force`: the app pinned it, `device`: kept locally because the server has no settings). */
export type SettingSource = 'force' | 'user' | 'device' | 'tenant' | 'app' | 'default'

/** One setting of `GET /api/settings`: schema, layers and the server's effective value. */
export interface SettingEntry {
  key: string
  type: SettingType
  choices?: string[]
  min?: number
  max?: number
  /** Built-in default (null: the client's own default, e.g. the app's theme preset). */
  default: SettingValue
  /** Application default from the host configuration (`Keel:Settings:Defaults:{key}`). */
  app: SettingValue
  scopes: ('tenant' | 'user')[]
  group: string
  caption: string
  tenant: SettingValue
  locked: boolean
  user: SettingValue
  value: SettingValue
  source: 'default' | 'app' | 'tenant' | 'user'
}

export interface SettingsDocument {
  settings: SettingEntry[]
  tenantVersion: number
  /** null under view-as (the viewed user's preferences are never shown). */
  userVersion: number | null
  canEditTenant: boolean
  canEditUser: boolean
}

/** The organization layer as edited on the settings page. */
export interface TenantSettingsLayer {
  values: Record<string, SettingValue>
  locked: string[]
}

/** The built-in settings' keys. */
export const SETTING_KEYS = {
  viewStrategy: 'ui.viewStrategy',
  detailOpenMode: 'ui.detailOpenMode',
  maxTabs: 'ui.maxTabs',
  theme: 'ui.theme',
  colorScheme: 'ui.colorScheme',
  locale: 'ui.locale',
  pageSize: 'list.pageSize',
  trendRange: 'telemetry.defaultRange',
  trendLivePoll: 'telemetry.livePollSeconds',
  /** Age (seconds) after which a latest-value list cell is dimmed as stale. */
  seriesStale: 'telemetry.staleSeconds',
  /** `home` or a dashboard (`Module-Name`); offered by the server only when the app declares dashboards. */
  startPage: 'ui.startPage',
  /** The viewer zone (IANA): how date-times are shown and typed. */
  timeZone: 'time.zone',
  /** The formatting locale (BCP-47): numbers, dates, input patterns; independent of the language. */
  formatLocale: 'ui.formatLocale',
  /** `auto` (the formatting locale's), `mon`, `sun` or `sat`. */
  weekStart: 'ui.weekStart',
  /** Text sort order of lists, lookups and exports: `locale` (the formatting locale's collation, server-side) or `codepoint`. */
  sortOrder: 'ui.sortOrder',
  /** The organization's default currency (ISO 4217) of `currency` members without a row currency. */
  currency: 'money.currency',
  /** `metric` or `imperial`: display units of members with `convertUnits`. */
  unitSystem: 'ui.unitSystem',
} as const

export const WEEK_START_CHOICES = ['auto', 'mon', 'sun', 'sat'] as const

/** `telemetry.defaultRange` choices: the chart's own default, or a fixed preset. */
export const TREND_RANGE_CHOICES = ['chart', 'last15m', 'last1h', 'last24h', 'last7d', 'last30d'] as const
export type TrendRangeSetting = (typeof TREND_RANGE_CHOICES)[number]

export type ViewStrategy = 'single' | 'tabs'
export type DetailOpenMode = 'page' | 'drawer' | 'split'

/** The settings the shell and views apply (effective values). */
export interface UiSettings {
  viewStrategy: ViewStrategy
  detailOpenMode: DetailOpenMode
  maxTabs: number
  pageSize: number
  theme: string | null
  colorScheme: 'light' | 'dark' | 'auto' | null
  locale: string | null
  /** Initial range of trend charts ('chart': the chart's `defaultRange`). */
  trendRange: TrendRangeSetting
  /** Refresh interval (seconds) of a trend chart in live mode. */
  trendLivePoll: number
  /** Seconds after which a latest value (list columns of time-series properties) is shown as stale. */
  seriesStale: number
  /** The start page: `home` (the app's own) or a dashboard's setting choice (see `dashboardOfChoice`). */
  startPage: string
}

const entry = (key: string, type: SettingType, group: string, caption: string, def: SettingValue, extra: Partial<SettingEntry> = {}): SettingEntry => ({
  key, type, group, caption, default: def, app: null, scopes: ['tenant', 'user'], tenant: null, locked: false, user: null, value: def,
  source: 'default', ...extra,
})

/**
 * The built-in settings as the client knows them (same keys, ranges and defaults as the server's `BuiltInSettings`): used when the server
 * serves no settings (disabled, offline, signed out). The user's choices are then kept on this device.
 */
export const builtInSettings = (locales: readonly string[]): SettingEntry[] => [
  entry(SETTING_KEYS.theme, 'token', 'appearance', 'Theme', null),
  entry(SETTING_KEYS.colorScheme, 'choice', 'appearance', 'Color scheme', null, { choices: ['light', 'dark', 'auto'] }),
  entry(SETTING_KEYS.viewStrategy, 'choice', 'navigation', 'Open views', 'single', { choices: ['single', 'tabs'] }),
  entry(SETTING_KEYS.detailOpenMode, 'choice', 'navigation', 'Open details', 'page', { choices: ['page', 'drawer', 'split'] }),
  entry(SETTING_KEYS.maxTabs, 'int', 'navigation', 'Maximum open tabs', 10, { min: 2, max: 30 }),
  entry(SETTING_KEYS.pageSize, 'int', 'lists', 'Rows per page', 200, { min: 20, max: 500 }),
  entry(SETTING_KEYS.locale, 'choice', 'language', 'Language', null, { choices: [...locales] }),
  entry(SETTING_KEYS.timeZone, 'timeZone', 'regional', 'Time zone', null),
  entry(SETTING_KEYS.formatLocale, 'locale', 'regional', 'Formats', null),
  entry(SETTING_KEYS.weekStart, 'choice', 'regional', 'First day of the week', 'auto', { choices: [...WEEK_START_CHOICES] }),
  entry(SETTING_KEYS.sortOrder, 'choice', 'regional', 'Sort text', 'locale', { choices: ['locale', 'codepoint'] }),
  entry(SETTING_KEYS.trendRange, 'choice', 'telemetry', 'Trend chart range', 'chart', { choices: [...TREND_RANGE_CHOICES] }),
  entry(SETTING_KEYS.trendLivePoll, 'int', 'telemetry', 'Live trend refresh (seconds)', 15, { min: 5, max: 300 }),
  entry(SETTING_KEYS.seriesStale, 'int', 'telemetry', 'Latest value is stale after (seconds)', 300, { min: 10, max: 604800 }),
]

const TOKEN = /^[a-z][a-z0-9-]{0,39}$/

/** Is `value` allowed for `entry` (mirrors the server's validation; the server decides)? null is "not set" and always allowed. */
/** A `ui.startPage` value naming a runtime dashboard: `dash-{uuid without dashes}` (the server accepts any; visibility is checked on open). */
export const isRuntimeStartPage = (value: string): boolean => /^dash-[0-9a-f]{32}$/.test(value)

/** The start-page value of runtime dashboard `id` and back. */
export const runtimeStartPage = (id: string): string => `dash-${id.replace(/-/g, '').toLowerCase()}`
export const runtimeDashboardOfStartPage = (value: string): string | null =>
  isRuntimeStartPage(value) ? value.slice(5).replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5') : null

export const isValidSetting = (e: SettingEntry, value: SettingValue): boolean => {
  if (value === null) return true
  switch (e.type) {
    case 'choice':
      return typeof value === 'string' && ((e.choices ?? []).includes(value) || (e.key === SETTING_KEYS.startPage && isRuntimeStartPage(value)))
    case 'token':
      return typeof value === 'string' && TOKEN.test(value)
    case 'timeZone':
      return typeof value === 'string' && value.length <= 64 && isValidTimeZone(value)
    case 'locale':
      return typeof value === 'string' && isValidLocaleTag(value)
    case 'int':
      return typeof value === 'number' && Number.isInteger(value) && value >= (e.min ?? -Infinity) && value <= (e.max ?? Infinity)
    default:
      return typeof value === 'boolean'
  }
}

export interface ResolveOptions {
  /** Values the app pins (KeelProvider `settings.force`): they win over everything (e.g. an embedded demo). */
  force?: Record<string, SettingValue>
  /** App defaults in code (KeelProvider `settings.defaults`): below the host configuration, above the built-in default. */
  defaults?: Record<string, SettingValue>
  /** Device-local values: the user layer when the server serves no settings. */
  local?: Record<string, SettingValue>
  /** The server serves settings (false: `local` is the user layer). */
  server: boolean
}

export interface ResolvedSetting {
  value: SettingValue
  source: SettingSource
  locked: boolean
}

const has = (record: Record<string, SettingValue> | undefined, key: string): boolean =>
  record !== undefined && Object.prototype.hasOwnProperty.call(record, key) && record[key] !== null && record[key] !== undefined

/**
 * The effective value of a setting: a value the app forces, else a locked organization value (organization ?? app config ?? code default ??
 * built-in), else user (or the device when the server keeps none) ?? organization ?? app config ?? code default ?? built-in default.
 * Invalid values in any layer are skipped.
 */
export const resolveSetting = (e: SettingEntry, options: ResolveOptions): ResolvedSetting => {
  const valid = (v: SettingValue | undefined) => v !== undefined && v !== null && isValidSetting(e, v)
  if (has(options.force, e.key) && valid(options.force![e.key])) return { value: options.force![e.key]!, source: 'force', locked: true }
  const below: [SettingValue | undefined, SettingSource][] = [
    [e.tenant, 'tenant'],
    [e.app, 'app'],
    [options.defaults?.[e.key], 'app'],
    [e.default, 'default'],
  ]
  const pick = (layers: [SettingValue | undefined, SettingSource][], locked: boolean): ResolvedSetting => {
    for (const [v, source] of layers) if (valid(v)) return { value: v!, source, locked }
    return { value: null, source: 'default', locked }
  }
  if (e.locked) return pick(below, true)
  const user: [SettingValue | undefined, SettingSource] = options.server ? [e.user, 'user'] : [options.local?.[e.key], 'device']
  return pick([user, ...below], false)
}

/** Effective values of every entry, by key. */
export const resolveSettings = (entries: readonly SettingEntry[], options: ResolveOptions): Record<string, ResolvedSetting> =>
  Object.fromEntries(entries.map((e) => [e.key, resolveSetting(e, options)]))

const pickChoice = <T extends string>(value: SettingValue, allowed: readonly T[], fallback: T): T =>
  typeof value === 'string' && (allowed as readonly string[]).includes(value) ? (value as T) : fallback

/** The typed UI settings from resolved values (unknown or missing values fall back to the built-in defaults). */
export const uiSettingsOf = (resolved: Record<string, ResolvedSetting>): UiSettings => {
  const v = (key: string) => resolved[key]?.value ?? null
  const num = (key: string, fallback: number) => (typeof v(key) === 'number' ? (v(key) as number) : fallback)
  return {
    viewStrategy: pickChoice(v(SETTING_KEYS.viewStrategy), ['single', 'tabs'] as const, 'single'),
    detailOpenMode: pickChoice(v(SETTING_KEYS.detailOpenMode), ['page', 'drawer', 'split'] as const, 'page'),
    maxTabs: num(SETTING_KEYS.maxTabs, 10),
    pageSize: num(SETTING_KEYS.pageSize, 200),
    theme: typeof v(SETTING_KEYS.theme) === 'string' ? (v(SETTING_KEYS.theme) as string) : null,
    colorScheme: v(SETTING_KEYS.colorScheme) === null ? null : pickChoice(v(SETTING_KEYS.colorScheme), ['light', 'dark', 'auto'] as const, 'auto'),
    locale: typeof v(SETTING_KEYS.locale) === 'string' ? (v(SETTING_KEYS.locale) as string) : null,
    trendRange: pickChoice(v(SETTING_KEYS.trendRange), TREND_RANGE_CHOICES, 'chart'),
    trendLivePoll: num(SETTING_KEYS.trendLivePoll, 15),
    seriesStale: num(SETTING_KEYS.seriesStale, 300),
    startPage: typeof v(SETTING_KEYS.startPage) === 'string' ? (v(SETTING_KEYS.startPage) as string) : 'home',
  }
}

/** The user layer after setting `key` to `value` (null removes it); locked keys and invalid values are left out. */
export const nextUserLayer = (entries: readonly SettingEntry[], key: string, value: SettingValue): Record<string, SettingValue> => {
  const values: Record<string, SettingValue> = {}
  for (const e of entries) {
    if (e.locked || !e.scopes.includes('user')) continue
    const v = e.key === key ? value : e.user
    if (v !== null && isValidSetting(e, v)) values[e.key] = v
  }
  return values
}

/** A loaded document with the user's preferences changed before it arrived applied on top (they are newer than the server's). */
export const withEarlyChanges = (document: SettingsDocument, early: ReadonlyMap<string, SettingValue>): SettingsDocument => ({
  ...document,
  settings: document.settings.map((e) => (early.has(e.key) && !e.locked && e.scopes.includes('user') ? { ...e, user: early.get(e.key)! } : e)),
})

/** The organization layer currently stored (for the admin form). */
export const tenantLayerOf = (entries: readonly SettingEntry[]): TenantSettingsLayer => ({
  values: Object.fromEntries(entries.filter((e) => e.tenant !== null).map((e) => [e.key, e.tenant])),
  locked: entries.filter((e) => e.locked).map((e) => e.key),
})

/** Settings requests of a {@link KeelClient}. */
export const settingsApi = (client: KeelClient) => ({
  get: async (signal?: AbortSignal): Promise<SettingsDocument> =>
    (await client.send('GET', '/settings', undefined, signal)).json() as Promise<SettingsDocument>,
  saveUser: async (values: Record<string, SettingValue>): Promise<SettingsDocument> =>
    (await client.send('PUT', '/settings/user', { values })).json() as Promise<SettingsDocument>,
  resetUser: async (): Promise<SettingsDocument> => (await client.send('DELETE', '/settings/user')).json() as Promise<SettingsDocument>,
  saveTenant: async (layer: TenantSettingsLayer, version: number): Promise<SettingsDocument> =>
    (await client.send('PUT', '/settings/tenant', layer, undefined, ifMatch(String(version)))).json() as Promise<SettingsDocument>,
  resetTenant: async (version: number): Promise<SettingsDocument> =>
    (await client.send('DELETE', '/settings/tenant', undefined, undefined, ifMatch(String(version)))).json() as Promise<SettingsDocument>,
})

const LOCAL_KEY = 'keel.settings.local'

/** Device-local values (the user layer while the server serves no settings). */
export const readLocalSettings = (): Record<string, SettingValue> => {
  try {
    const raw = globalThis.localStorage?.getItem(LOCAL_KEY)
    const parsed: unknown = raw ? JSON.parse(raw) : null
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {}
    return Object.fromEntries(
      Object.entries(parsed as Record<string, unknown>).filter(
        (e): e is [string, SettingValue] => typeof e[1] === 'string' || typeof e[1] === 'number' || typeof e[1] === 'boolean',
      ),
    )
  } catch {
    return {}
  }
}

export const writeLocalSettings = (values: Record<string, SettingValue>): void => {
  try {
    globalThis.localStorage?.setItem(LOCAL_KEY, JSON.stringify(values))
  } catch {
    // storage unavailable: the choice lasts for this page
  }
}
