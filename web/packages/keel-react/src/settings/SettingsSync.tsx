import { useMantineColorScheme, type MantineColorScheme } from '@mantine/core'
import { useEffect, useRef } from 'react'
import { useKeelTheme } from '../theme/KeelThemeProvider'
import { resolveSetting, SETTING_KEYS } from './settings'
import { useSettingsController } from './SettingsProvider'

/**
 * Applies the appearance settings to {@link KeelThemeProvider} and Mantine: `ui.theme` (the user's preference is adopted as the device
 * choice; organization / app defaults and locks go to the theme controller) and `ui.colorScheme`. A preset chosen in the theme menu is
 * saved as the user's preference. A device choice made before settings existed moves to the user's settings once (signed in, writable).
 */
export function SettingsThemeSync() {
  const settings = useSettingsController()
  const controller = useKeelTheme()
  const { colorScheme, setColorScheme } = useMantineColorScheme()
  const theme = settings?.resolved[SETTING_KEYS.theme]
  const themeEntry = settings?.entries.find((e) => e.key === SETTING_KEYS.theme)
  const below = themeEntry && settings ? resolveSetting({ ...themeEntry, user: null }, { server: settings.server }) : null
  const themeValue = typeof theme?.value === 'string' ? theme.value : null
  const themeSource = theme?.source ?? 'default'
  const themeLocked = theme?.locked ?? false
  const belowValue = typeof below?.value === 'string' && below.source !== 'default' ? below.value : null
  const adopt = controller?.adoptPreset
  const setSettingsPreset = controller?.setSettingsPreset
  const server = settings?.server ?? false
  const canWrite = settings?.canEditUser ?? false
  const userPreset = controller?.userPreset ?? null
  const setUser = settings?.setUser
  const migrated = useRef(false)

  // Organization / app default and lock.
  useEffect(() => {
    if (!setSettingsPreset) return
    setSettingsPreset(themeLocked ? { preset: themeValue, locked: true } : belowValue ? { preset: belowValue, locked: false } : null)
  }, [setSettingsPreset, themeLocked, themeValue, belowValue])
  useEffect(() => (setSettingsPreset ? () => setSettingsPreset(null) : undefined), [setSettingsPreset])

  // The user's own preference (server) becomes the device choice; a device choice without one moves to the server once.
  useEffect(() => {
    if (!adopt || !server || themeLocked) return
    if (themeSource === 'user') adopt(themeValue)
    else if (userPreset && canWrite && !migrated.current && setUser) {
      migrated.current = true
      void setUser(SETTING_KEYS.theme, userPreset)
    }
    // userPreset is read on purpose without re-running: later device choices arrive through onPresetChosen.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [adopt, server, themeLocked, themeSource, themeValue, canWrite, setUser])

  // Choices in the theme menu are saved as the user's preference.
  const onChosen = controller?.onPresetChosen
  const save = useRef(setUser)
  useEffect(() => {
    save.current = setUser
  }, [setUser])
  useEffect(() => {
    if (!onChosen) return
    return onChosen((id) => void save.current?.(SETTING_KEYS.theme, id))
  }, [onChosen])

  // Color scheme: an explicit setting (user, organization, app, locked) wins over the device's last toggle.
  const scheme = settings?.resolved[SETTING_KEYS.colorScheme]
  const schemeValue = typeof scheme?.value === 'string' ? (scheme.value as MantineColorScheme) : null
  const schemeExplicit = !!scheme && scheme.source !== 'default'
  useEffect(() => {
    if (schemeValue && schemeExplicit && schemeValue !== colorScheme) setColorScheme(schemeValue)
    // colorScheme is compared, not followed: the device toggle must not re-apply the setting.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [schemeValue, schemeExplicit, setColorScheme])
  return null
}

/** Sets the color scheme and saves it as the user's preference (also outside KeelProvider: then only the device keeps it). */
export function useColorSchemeChoice(): { set: (scheme: MantineColorScheme) => void; locked: boolean } {
  const { setColorScheme } = useMantineColorScheme()
  const settings = useSettingsController()
  const locked = settings?.resolved[SETTING_KEYS.colorScheme]?.locked ?? false
  return {
    locked,
    set: (scheme) => {
      if (locked) return
      setColorScheme(scheme)
      void settings?.setUser(SETTING_KEYS.colorScheme, scheme)
    },
  }
}

/** A locale the settings choose: `strong` (locked, or the user's own) beats the device's choice; otherwise it only beats the app's. */
export interface SettingsLocale {
  value: string
  strong: boolean
  locked: boolean
}

/**
 * Hands the `ui.locale` setting to KeelProvider (which keeps the locale above this provider) and lets the language switcher save the
 * user's choice through `persist`.
 */
export function SettingsLocaleSync({ onLocale, persist }: { onLocale: (locale: SettingsLocale | null) => void; persist: { current: ((locale: string) => void) | null } }) {
  const settings = useSettingsController()
  const locale = settings?.resolved[SETTING_KEYS.locale]
  const value = typeof locale?.value === 'string' ? locale.value : null
  const source = locale?.source ?? 'default'
  const locked = locale?.locked ?? false
  const strong = locked || source === 'user' || source === 'force'
  useEffect(() => {
    onLocale(value && source !== 'default' && source !== 'device' ? { value, strong, locked } : null)
  }, [onLocale, value, source, strong, locked])
  const setUser = settings?.setUser
  useEffect(() => {
    persist.current = setUser ? (l) => void setUser(SETTING_KEYS.locale, l) : null
    return () => {
      persist.current = null
    }
  }, [persist, setUser])
  return null
}

/** The regional settings a user or organization chose (null: not set, the server's meta / the browser decide). */
export interface SettingsRegional {
  timeZone: string | null
  formatLocale: string | null
  weekStart: 'mon' | 'sun' | 'sat' | null
  /** `money.currency` (organization default currency). */
  currency?: string | null
  /** `ui.unitSystem`. */
  unitSystem?: string | null
}

/**
 * Hands `time.zone`, `ui.formatLocale` and `ui.weekStart` to KeelProvider as soon as they change (meta carries the same values resolved
 * on the server, but is cached; a change on the settings page applies at once). Only explicit values (any source but the built-in
 * default) count.
 */
export function SettingsRegionalSync({ onRegional }: { onRegional: (regional: SettingsRegional) => void }) {
  const settings = useSettingsController()
  const pick = (key: string): string | null => {
    const r = settings?.resolved[key]
    return r && r.source !== 'default' && typeof r.value === 'string' ? r.value : null
  }
  // The zone's organization / app value ranks BELOW the profile's zoneinfo claim (server: user ?? claim ?? organization), so only the
  // user's own or a locked value is applied here; meta.timeZone carries the rest.
  const zone = settings?.resolved[SETTING_KEYS.timeZone]
  const timeZone = zone && (zone.locked || zone.source === 'user' || zone.source === 'device' || zone.source === 'force') ? pick(SETTING_KEYS.timeZone) : null
  const formatLocale = pick(SETTING_KEYS.formatLocale)
  const week = pick(SETTING_KEYS.weekStart)
  const weekStart = week === 'mon' || week === 'sun' || week === 'sat' ? week : null
  const currency = pick(SETTING_KEYS.currency)
  const unitSystem = pick(SETTING_KEYS.unitSystem)
  useEffect(() => {
    onRegional({ timeZone, formatLocale, weekStart, currency, unitSystem })
  }, [onRegional, timeZone, formatLocale, weekStart, currency, unitSystem])
  return null
}
