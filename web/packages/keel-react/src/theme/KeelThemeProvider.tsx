import {
  localStorageColorSchemeManager,
  MantineProvider,
  type MantineColorScheme,
  type MantineColorSchemeManager,
  type MantineThemeOverride,
} from '@mantine/core'
import { createContext, use, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { createKeelTheme, type ResolvedKeelTheme } from './createKeelTheme'
import { findThemePreset, isPresetId, themePresets } from './presets'
import { usePresetStylesheet, useRootPresetAttribute } from './presetStyles'
import type { KeelBrandingTokens, KeelThemeSpec } from './spec'

/** Branding tokens plus the tenant's default preset, as pushed by `BrandingSync` (inside KeelProvider). */
export interface KeelThemeBranding extends KeelBrandingTokens {
  theme?: string | null
}

export interface KeelThemeContextValue {
  /** Presets offered in the theme menu (registered ones and the provider's `presets`). */
  presets: KeelThemeSpec[]
  /** The active preset: the user's choice, else the tenant's default, else the provider's `defaultPreset`. */
  presetId: string
  /** The user's explicit choice (persisted locally), null when following the tenant / app default. */
  userPreset: string | null
  /** Chooses a preset for this user on this device (null = follow the default again). */
  setPreset: (id: string | null) => void
  resolved: ResolvedKeelTheme
  /** The app's base theme (what presets refine), e.g. for previews. */
  base: MantineThemeOverride | undefined
  branding: KeelThemeBranding | null
  /** Applies (or clears) the tenant branding tokens; called by `BrandingSync`. */
  setBranding: (branding: KeelThemeBranding | null) => void
  /** The organization's / app's default preset from the layered settings (`ui.theme`) and whether it is locked; set by the settings sync. */
  settingsPreset: KeelSettingsPreset | null
  setSettingsPreset: (preset: KeelSettingsPreset | null) => void
  /** Adopts the user's stored preference (from the server) for this page only: not reported as a new choice, not written to storage. */
  adoptPreset: (id: string | null) => void
  /** Subscribes to the user's choices made through {@link setPreset} (the settings sync saves them); returns the unsubscribe. */
  onPresetChosen: (listener: (id: string | null) => void) => () => void
}

/** The default preset the layered settings provide (`ui.theme`): `locked` presets cannot be changed by the user. */
export interface KeelSettingsPreset {
  preset: string | null
  locked: boolean
}

const KeelThemeContext = createContext<KeelThemeContextValue | null>(null)

/** The theme controller, or null when the app renders its own MantineProvider (the shell then shows the plain scheme toggle). */
export const useKeelTheme = (): KeelThemeContextValue | null => use(KeelThemeContext)

export interface KeelThemeProviderProps {
  /** The app's Mantine theme (`createTheme(...)`): the base that presets and tenant branding refine. */
  theme?: MantineThemeOverride
  /** Preset used when neither the user nor the tenant chose one (default `default`). */
  defaultPreset?: string
  /** Extra presets of this app (also see `registerThemePreset`). */
  presets?: readonly KeelThemeSpec[]
  defaultColorScheme?: MantineColorScheme
  /** Where the color scheme is persisted (default: localStorage `keel-color-scheme`). */
  colorSchemeManager?: MantineColorSchemeManager
  /** localStorage key of the user's preset choice (default `keel.theme`). */
  storageKey?: string
  children: ReactNode
}

const readStored = (key: string): string | null => {
  try {
    const value = globalThis.localStorage?.getItem(key) ?? null
    return isPresetId(value) ? value : null
  } catch {
    return null
  }
}

const writeStored = (key: string, value: string | null) => {
  try {
    if (value) globalThis.localStorage?.setItem(key, value)
    else globalThis.localStorage?.removeItem(key)
  } catch {
    // storage unavailable: the choice lasts for this page
  }
}

/** The preset that applies: a known user choice, else a known tenant default, else the app default, else `default`. */
export const effectivePreset = (
  userPreset: string | null,
  tenantDefault: string | null | undefined,
  appDefault: string | undefined,
  extra: readonly KeelThemeSpec[] = [],
  settings: KeelSettingsPreset | null = null,
): KeelThemeSpec =>
  (settings?.locked ? findThemePreset(settings.preset, extra) : undefined) ??
  findThemePreset(userPreset, extra) ??
  findThemePreset(settings?.preset, extra) ??
  findThemePreset(tenantDefault, extra) ??
  findThemePreset(appDefault, extra) ??
  findThemePreset('default')!

/**
 * Mantine provider with Keel themes: composes the app theme, the active preset and the tenant's branding tokens ({@link createKeelTheme}),
 * persists the user's preset (localStorage, synchronized across tabs and frames) and color scheme, and lets the shell's theme menu and
 * `BrandingSync` change them at runtime. Apps that keep a plain `MantineProvider` keep working unchanged.
 */
export function KeelThemeProvider(props: KeelThemeProviderProps) {
  const storageKey = props.storageKey ?? 'keel.theme'
  const [userPreset, setUserPreset] = useState<string | null>(() => readStored(storageKey))
  const [branding, setBranding] = useState<KeelThemeBranding | null>(null)
  const [settingsPreset, setSettingsPreset] = useState<KeelSettingsPreset | null>(null)
  const listeners = useRef(new Set<(id: string | null) => void>())
  const [manager] = useState(() => props.colorSchemeManager ?? localStorageColorSchemeManager({ key: 'keel-color-scheme' }))
  useEffect(() => {
    const onStorage = (e: StorageEvent) => {
      if (e.key === storageKey) setUserPreset(isPresetId(e.newValue) ? e.newValue : null)
    }
    globalThis.addEventListener?.('storage', onStorage)
    return () => globalThis.removeEventListener?.('storage', onStorage)
  }, [storageKey])
  const extra = props.presets ?? []
  const spec = effectivePreset(userPreset, branding?.theme, props.defaultPreset, extra, settingsPreset)
  const tokens = branding ? `${branding.primaryColor ?? ''}|${branding.radius ?? ''}|${branding.font ?? ''}` : ''
  // Recomposed only when the preset, the branding tokens or the base theme change.
  const resolved = useMemo(() => createKeelTheme(spec, { base: props.theme, branding }), [spec, tokens, props.theme])
  const presets = [...themePresets().filter((p) => !extra.some((e) => e.id === p.id)), ...extra]
  // The active preset's id on <html> and its scoped stylesheet in <head>; both follow a switch and are removed with the provider.
  useRootPresetAttribute(spec.id)
  usePresetStylesheet(spec)
  const value: KeelThemeContextValue = {
    presets,
    presetId: spec.id,
    userPreset,
    setPreset: (id) => {
      writeStored(storageKey, id)
      setUserPreset(id)
      for (const listener of listeners.current) listener(id)
    },
    // Adopting the user's saved preference changes this page only: writing it to storage would broadcast it to every other frame and tab,
    // where a stale or another user's preference would overwrite a newer choice (the server keeps it; each page adopts it on load).
    adoptPreset: (id) => setUserPreset(id),
    onPresetChosen: (listener) => {
      listeners.current.add(listener)
      return () => {
        listeners.current.delete(listener)
      }
    },
    settingsPreset,
    setSettingsPreset,
    resolved,
    base: props.theme,
    branding,
    setBranding,
  }
  return (
    <KeelThemeContext value={value}>
      <MantineProvider
        theme={resolved.theme}
        cssVariablesResolver={resolved.cssVariablesResolver}
        forceColorScheme={resolved.forceColorScheme}
        defaultColorScheme={props.defaultColorScheme ?? 'auto'}
        colorSchemeManager={manager}
      >
        {props.children}
      </MantineProvider>
    </KeelThemeContext>
  )
}
