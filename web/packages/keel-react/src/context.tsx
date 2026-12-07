import { DatesProvider } from '@mantine/dates'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import 'dayjs/locale/tr'
import { createContext, use, useCallback, useEffect, useRef, useState, useSyncExternalStore, type ReactNode } from 'react'
import { KeelClient, sessionMetaCache, type TokenGetter } from './api/client'
import { useMeta } from './api/hooks'
import { currentFormatLocale, matchUiLocale, requestedLocale, setI18n, t, uiLocales } from './i18n/i18n'
import { rememberWeekStart } from './api/periods'
import { resolveFormatLocale, resolveWeekStart, weekendOf } from './i18n/locale'
import { dayjsLocaleCandidates, loadDayjsLocale, loadedDayjsLocale } from './i18n/dayjsLocales'
import { I18nContext, type KeelI18n } from './i18n/I18nContext'
import type { EntityMeta, Row, ViewAsRequest, ViewAsSession } from './api/types'
import { setViewAsScope, setViewAsSession, subscribeViewAs, viewAsIdentity, viewAsSession, viewAsToken } from './api/viewAs'
import type { KeelRegistry } from './registry/registry'
import { createDefaultRegistry } from './registry/defaults'
import { LiveUpdates } from './live/LiveUpdates'
import { BrandingSync } from './branding/BrandingSync'
import { KeelSettingsProvider, type KeelSettingsOptions } from './settings/SettingsProvider'
import { setDefaultCurrency } from './money'
import { setUnitSystem } from './unitConversion'
import { SettingsLocaleSync, SettingsRegionalSync, SettingsThemeSync, type SettingsLocale, type SettingsRegional } from './settings/SettingsSync'

export interface KeelUser {
  id: string
  name?: string
  /** Tenant id (criteria variable currentTenantId in Conditional Appearance); optional. */
  tenantId?: string
}

export interface KeelContextValue {
  client: KeelClient
  registry: KeelRegistry
  user: KeelUser | null
  /** Values sent on create for creatable members (e.g. OwnerId = current user), whether or not the form shows them. */
  newObjectDefaults: (entity: EntityMeta) => Row
  /** A read-only view-as session is active: views hide create, save, delete and actions (the server rejects them anyway). */
  readOnly: boolean
  /** The active view-as session (roles, user, expiry), if any. */
  viewAs: ViewAsSession | null
  /** Starts an audited view-as session (administrators; POST /security/view-as) and reloads every view as those roles. */
  startViewAs: (request: ViewAsRequest) => Promise<ViewAsSession>
  /** Ends the view-as session and reloads every view as the signed-in user. */
  exitViewAs: () => void
}

const KeelContext = createContext<KeelContextValue | null>(null)

export interface KeelProviderProps {
  /** API base URL, e.g. "http://localhost:5080/api". Ignored when `client` is given. */
  baseUrl?: string
  /** Returns the bearer token for each request. Ignored when `client` is given. */
  getToken?: TokenGetter
  onUnauthorized?: () => void
  client?: KeelClient
  registry?: KeelRegistry
  user?: KeelUser | null
  newObjectDefaults?: (entity: EntityMeta) => Row
  /** Supply to share a QueryClient with the app; otherwise the provider creates one. */
  queryClient?: QueryClient
  /**
   * UI locale chosen by the app. The user's choice in the switcher (localStorage `keel.locale`) wins; without either the server
   * negotiates (locale claim, then Accept-Language) and the UI follows meta.locale.
   */
  locale?: string
  /**
   * IANA time zone for date-time values (display AND input); otherwise the user's `time.zone` setting, else the server's resolved viewer
   * zone (meta.timeZone: zoneinfo claim, organization, install default), else the browser's.
   */
  timeZone?: string
  /**
   * Formatting locale (BCP-47: numbers, dates, first day of the week), independent of the UI language; otherwise `ui.formatLocale`,
   * else meta.formatLocale, else the browser's full tag (navigator.language), else the UI language.
   */
  formatLocale?: string
  /** First day of the week (`mon`, `sun`, `sat`); otherwise `ui.weekStart`, meta.weekStart, else the formatting locale's. */
  weekStart?: 'mon' | 'sun' | 'sat'
  /**
   * Live updates (GET /api/events): other users' changes refresh lists and clean forms; dirty forms show a banner. On by default when
   * the server announces it (meta.live.enabled); false turns it off.
   */
  live?: boolean
  /**
   * Tenant branding (GET /api/branding): logo, app name, favicon and design tokens applied at runtime (tokens need a KeelThemeProvider
   * above). On by default; false skips the request.
   */
  branding?: boolean
  /**
   * Layered settings (GET /api/settings: app defaults → organization defaults and locks → user preferences): `defaults` are the app's
   * defaults in code, `force` pins values (e.g. an embedded demo forces `ui.viewStrategy: 'single'`).
   */
  settings?: KeelSettingsOptions
  children: ReactNode
}

const LOCALE_STORAGE_KEY = 'keel.locale'

const storedLocale = (): string | undefined => {
  try {
    return globalThis.localStorage?.getItem(LOCALE_STORAGE_KEY) ?? undefined
  } catch {
    return undefined
  }
}

const browserLocale = (): string | undefined => globalThis.navigator?.language

export interface MetaRegional {
  timeZone?: string
  formatLocale?: string
  weekStart?: string
}

/** Follows the server-negotiated locale and the server-resolved viewer zone / formatting locale / week start (all optional). */
function MetaLocaleSync({ explicit, onLocale, onRegional }: { explicit: boolean; onLocale: (l: string) => void; onRegional: (r: MetaRegional) => void }) {
  const meta = useMeta()
  const serverLocale = meta.data?.locale
  const timeZone = meta.data?.timeZone
  // meta.formatLocale is authoritative only when a setting chose it; otherwise it echoes this client's own guess (X-Keel-Format-Locale).
  const source = meta.data?.formatLocaleSource
  const formatLocale = source === 'user' || source === 'tenant' || source === 'app' ? meta.data?.formatLocale : undefined
  const weekStart = meta.data?.weekStart
  useEffect(() => {
    if (!explicit && serverLocale) onLocale(matchUiLocale(serverLocale))
  }, [explicit, serverLocale, onLocale])
  useEffect(() => {
    if (timeZone || formatLocale || weekStart) onRegional({ timeZone, formatLocale, weekStart })
  }, [timeZone, formatLocale, weekStart, onRegional])
  return null
}

/** Loads the dayjs locale of the pickers on demand (names in the UI language, regional variant from the formatting locale). */
function useDayjsLocale(uiLanguage: string, formatLocale: string): string {
  const candidates = dayjsLocaleCandidates(uiLanguage, formatLocale)
  const key = candidates.join('|')
  const [loaded, setLoaded] = useState<{ key: string; name: string } | null>(null)
  useEffect(() => {
    let live = true
    void loadDayjsLocale(key.split('|')).then((name) => {
      if (live) setLoaded({ key, name })
    })
    return () => {
      live = false
    }
  }, [key])
  return loaded?.key === key ? loaded.name : loadedDayjsLocale(candidates)
}

const noDefaults = () => ({})

export const createKeelQueryClient = () =>
  new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: 30_000,
        // Client errors (4xx: validation, permission, not found) are final; network / 5xx errors retry twice.
        retry: (count, error) => {
          const status = (error as { status?: number }).status
          return count < 2 && !(status !== undefined && status >= 400 && status < 500)
        },
        refetchOnWindowFocus: false,
      },
    },
  })

/** Provides the API client, component registry and React Query to all Keel views. */
export function KeelProvider(props: KeelProviderProps) {
  const [device, setDevice] = useState(storedLocale)
  const [settingsLocale, setSettingsLocale] = useState<SettingsLocale | null>(null)
  const onSettingsLocale = useCallback((next: SettingsLocale | null) => setSettingsLocale(next), [])
  const persistLocale = useRef<((locale: string) => void) | null>(null)
  // The settings' strong value (locked or the user's own) ?? this device's choice ?? organization / app setting ?? the app's prop.
  const requested = (settingsLocale?.strong ? settingsLocale.value : undefined) ?? device ?? settingsLocale?.value ?? props.locale
  const [negotiated, setNegotiated] = useState(() => matchUiLocale(browserLocale()))
  const [server, setServer] = useState<MetaRegional>({})
  const [regional, setRegional] = useState<SettingsRegional | null>(null)
  const onRegional = useCallback((next: SettingsRegional) => setRegional(next), [])
  const locale = requested ? matchUiLocale(requested) : negotiated
  // Explicit (app prop) ?? the user's / organization's setting ?? the server's resolved value ?? the browser's suggestion.
  const timeZone = props.timeZone ?? regional?.timeZone ?? server.timeZone
  const formatLocale = resolveFormatLocale({ explicit: props.formatLocale ?? regional?.formatLocale, server: server.formatLocale, browser: browserLocale(), uiLanguage: locale, catalogs: uiLocales() })
  // The server's week start belongs to the formatting locale it resolved; a newer locale (settings, prop) derives its own.
  const weekStart = resolveWeekStart(formatLocale, props.weekStart ?? regional?.weekStart ?? (server.formatLocale === formatLocale ? server.weekStart : null))
  const datesLocale = useDayjsLocale(locale, formatLocale)
  // Module state read by t(), the formatters, the client (X-Keel-Locale) and the meta query key; set before the subtree renders.
  setI18n({ locale, timeZone: timeZone ?? null, requested: requested ? locale : null, formatLocale })
  rememberWeekStart({ weekStart: weekStart === 0 ? 'sun' : weekStart === 6 ? 'sat' : 'mon' }) // relative periods (thisWeek…) use the same first day as the pickers
  setViewAsScope(props.user?.id ?? 'anonymous')
  setDefaultCurrency(regional?.currency)
  setUnitSystem(regional?.unitSystem)
  const [client] = useState(
    () =>
      props.client ??
      new KeelClient({
        baseUrl: props.baseUrl ?? '/api',
        getToken: props.getToken,
        onUnauthorized: props.onUnauthorized,
        getLocale: requestedLocale,
        getFormatLocale: currentFormatLocale,
        viewAsToken,
        metaCache: sessionMetaCache(props.user?.id ?? 'anonymous'),
      }),
  )
  const [registry] = useState(() => props.registry ?? createDefaultRegistry())
  const [queryClient] = useState(() => props.queryClient ?? createKeelQueryClient())
  const viewAs = useSyncExternalStore(subscribeViewAs, viewAsSession, () => null)
  const switchViewAs = (session: ViewAsSession | null) => {
    // Nothing fetched as one identity may be shown as the other: drop every cached query, then switch.
    void queryClient.cancelQueries()
    queryClient.clear()
    setViewAsSession(session)
  }
  useEffect(() => {
    if (!viewAs) return
    const timer = setTimeout(() => switchViewAs(null), Math.max(0, Date.parse(viewAs.expiresAt) - Date.now()))
    return () => clearTimeout(timer) // re-armed per session
  }, [viewAs])
  const value: KeelContextValue = {
    client,
    registry,
    user: props.user ?? null,
    newObjectDefaults: props.newObjectDefaults ?? noDefaults,
    readOnly: viewAs !== null,
    viewAs,
    startViewAs: async (request) => {
      const session = await client.startViewAs(request)
      switchViewAs(session)
      return session
    },
    exitViewAs: () => switchViewAs(null),
  }
  const scope = viewAsIdentity(props.user?.id ?? 'anonymous', viewAs)
  const setLocale = (next: string) => {
    if (settingsLocale?.locked) return
    try {
      globalThis.localStorage?.setItem(LOCALE_STORAGE_KEY, next)
    } catch {
      // storage unavailable: the choice lasts for this page
    }
    setDevice(next)
    persistLocale.current?.(next)
  }
  const i18n: KeelI18n = { locale, timeZone, formatLocale, weekStart, locales: uiLocales(), setLocale, t, localeLocked: settingsLocale?.locked ?? false }
  return (
    <QueryClientProvider client={queryClient}>
      <KeelContext value={value}>
        <I18nContext value={i18n}>
          <MetaLocaleSync explicit={!!requested} onLocale={setNegotiated} onRegional={setServer} />
          {props.live !== false ? <LiveUpdates key={scope} /> : null}
          {props.branding !== false ? <BrandingSync /> : null}
          <KeelSettingsProvider options={props.settings} scope={scope}>
            <SettingsThemeSync />
            <SettingsLocaleSync onLocale={onSettingsLocale} persist={persistLocale} />
            <SettingsRegionalSync onRegional={onRegional} />
            <DatesProvider settings={{ locale: datesLocale, firstDayOfWeek: weekStart, weekendDays: weekendOf(formatLocale) }}>
              {/* Keyed by locale, formats, time zone and view-as identity: the subtree remounts so memoized texts, formats and data are rebuilt. */}
              <LocaleScope key={`${locale}|${formatLocale}|${weekStart}|${timeZone ?? ''}|${regional?.currency ?? ''}|${regional?.unitSystem ?? ''}|${scope}`}>{props.children}</LocaleScope>
            </DatesProvider>
          </KeelSettingsProvider>
        </I18nContext>
      </KeelContext>
    </QueryClientProvider>
  )
}

function LocaleScope({ children }: { children: ReactNode }) {
  return <>{children}</>
}

export const useKeel = (): KeelContextValue => {
  const value = use(KeelContext)
  if (!value) throw new Error('useKeel must be used inside <KeelProvider>.')
  return value
}
