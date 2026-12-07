import { notifications } from '@mantine/notifications'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { createContext, use, useRef, useState, type ReactNode } from 'react'
import { errorMessage } from '../api/client'
import { useMeta } from '../api/hooks'
import { useKeel } from '../context'
import { t, uiLocales } from '../i18n/i18n'
import {
  builtInSettings,
  nextUserLayer,
  readLocalSettings,
  resolveSettings,
  settingsApi,
  uiSettingsOf,
  writeLocalSettings,
  type ResolvedSetting,
  type SettingEntry,
  type SettingsDocument,
  type SettingValue,
  type TenantSettingsLayer,
  type UiSettings,
  withEarlyChanges,
} from './settings'

/** App-level settings options (KeelProvider `settings`). */
export interface KeelSettingsOptions {
  /** Application defaults in code (below `Keel:Settings:Defaults:*` of the host, above the built-in defaults). */
  defaults?: Record<string, SettingValue>
  /** Values pinned by the app: they win over every layer and the settings page shows them read-only (e.g. an embedded demo). */
  force?: Record<string, SettingValue>
}

export interface KeelSettingsController {
  /** Every setting (the server's schema, or the built-ins while the server serves none). */
  entries: SettingEntry[]
  resolved: Record<string, ResolvedSetting>
  ui: UiSettings
  /** The server document (null in device-only mode). */
  document: SettingsDocument | null
  /** Settings are stored on the server (false: on this device only). */
  server: boolean
  canEditUser: boolean
  canEditTenant: boolean
  /** Sets (null: removes) the caller's preference; applied at once, saved in the background. */
  setUser: (key: string, value: SettingValue) => Promise<void>
  resetUser: () => Promise<void>
  saveTenant: (layer: TenantSettingsLayer) => Promise<void>
  resetTenant: () => Promise<void>
}

const SettingsContext = createContext<KeelSettingsController | null>(null)

/** The settings controller, or null outside KeelProvider. */
export const useSettingsController = (): KeelSettingsController | null => use(SettingsContext)

const builtInFallback = builtInSettings(['en'])
const fallbackUi = uiSettingsOf(resolveSettings(builtInFallback, { server: false }))

/** The effective UI settings (built-in defaults outside KeelProvider). */
export const useUiSettings = (): UiSettings => use(SettingsContext)?.ui ?? fallbackUi

export const settingsKey = ['keel', 'settings'] as const

/**
 * Loads the layered settings (when meta announces them), resolves the effective values with the app's defaults and pinned values, and
 * saves the caller's preferences — on the server, or on this device while the server keeps none (disabled, signed out, unreachable).
 * Writes are serialized; only the latest answer is applied, so fast changes never come back out of order.
 */
export function KeelSettingsProvider({ options, scope, children }: { options?: KeelSettingsOptions; scope: string; children: ReactNode }) {
  const { client, readOnly } = useKeel()
  const meta = useMeta()
  const queryClient = useQueryClient()
  const announced = !!meta.data?.settings
  const queryKey = [...settingsKey, scope] as const
  // Preferences changed before the server's settings arrived (meta or GET /settings still loading). They are applied on this device at
  // once and win over the loaded document: the first document the UI sees already carries them (and they are saved), so a slow first
  // load never reverts a choice the user just made.
  const early = useRef(new Map<string, SettingValue>())
  const query = useQuery({
    queryKey,
    queryFn: async ({ signal }) => {
      const loaded = await settingsApi(client).get(signal)
      if (early.current.size === 0 || readOnly || !loaded.canEditUser) {
        early.current.clear()
        return loaded
      }
      const merged = withEarlyChanges(loaded, early.current)
      early.current.clear()
      return settingsApi(client).saveUser(nextUserLayer(merged.settings, '', null)).catch(() => merged)
    },
    enabled: announced,
    staleTime: 5 * 60_000,
    retry: false,
  })
  const [local, setLocal] = useState(readLocalSettings)
  const chain = useRef<Promise<unknown>>(Promise.resolve())
  const sequence = useRef(0)
  const document = announced && query.data ? query.data : null
  const server = document !== null
  const entries = document?.settings ?? builtInSettings(uiLocales())
  const resolved = resolveSettings(entries, { server, local, defaults: options?.defaults, force: options?.force })
  const apply = (next: SettingsDocument) => queryClient.setQueryData(queryKey, next)
  const failed = (error: unknown) => {
    notifications.show({ color: 'red', title: t('settings.saveFailed'), message: errorMessage(error) })
    void queryClient.invalidateQueries({ queryKey })
  }
  /** Runs `write` after the previous write; applies its answer only when no newer write was started. */
  const enqueue = (write: () => Promise<SettingsDocument>): Promise<void> => {
    const ticket = ++sequence.current
    const run = chain.current.then(write).then(
      (next) => {
        if (ticket === sequence.current) apply(next)
      },
      (error: unknown) => failed(error),
    )
    chain.current = run
    return run
  }
  /** The latest document: the cache (optimistic updates of earlier calls in the same tick included), not this render's copy. */
  const current = () => (announced || !meta.data ? (queryClient.getQueryData<SettingsDocument>(queryKey) ?? document) : null)
  const setUser = async (key: string, value: SettingValue) => {
    const latest = current()
    if (!latest) {
      // Still loading (or device-only): applied here at once; remembered for the server's document unless it is known to keep none.
      if (!meta.data || announced) early.current.set(key, value)
      const next = { ...local }
      if (value === null) delete next[key]
      else next[key] = value
      writeLocalSettings(next)
      setLocal(next)
      return
    }
    if (readOnly || !latest.canEditUser) return
    const values = nextUserLayer(latest.settings, key, value)
    // Optimistic: the new value applies at once; an older refetch still in flight must not overwrite it.
    void queryClient.cancelQueries({ queryKey })
    apply({ ...latest, settings: latest.settings.map((e) => (e.key === key ? { ...e, user: value } : e)) })
    await enqueue(() => settingsApi(client).saveUser(values))
  }
  const controller: KeelSettingsController = {
    entries,
    resolved,
    ui: uiSettingsOf(resolved),
    document,
    server,
    canEditUser: document ? !readOnly && document.canEditUser : !readOnly,
    canEditTenant: document ? !readOnly && document.canEditTenant : false,
    setUser,
    resetUser: async () => {
      if (!document) {
        writeLocalSettings({})
        setLocal({})
        return
      }
      if (readOnly) return
      await enqueue(() => settingsApi(client).resetUser())
    },
    saveTenant: async (layer) => {
      if (!document) return
      apply(await settingsApi(client).saveTenant(layer, document.tenantVersion))
    },
    resetTenant: async () => {
      if (!document) return
      apply(await settingsApi(client).resetTenant(document.tenantVersion))
    },
  }
  return <SettingsContext value={controller}>{children}</SettingsContext>
}
