import type { MantineColorsTuple } from '@mantine/core'
import { fluentPreset } from './fluent/preset'
import type { KeelThemeSpec } from './spec'

/** The app's own look (its base theme, unchanged). */
export const defaultPreset: KeelThemeSpec = { id: 'default', label: 'Default' }

/**
 * High-contrast dark theme for control rooms and wall displays: always dark, near-black surfaces with light text, a cyan accent with a
 * generated palette, square corners and stronger grid lines and focus rings.
 */
export const industrialDarkPreset: KeelThemeSpec = {
  id: 'industrial-dark',
  label: 'Industrial dark',
  primaryColor: '#22b8cf',
  radius: 'xs',
  forceColorScheme: 'dark',
  dark: ['#eef2f6', '#cdd6df', '#a3b1bf', '#738394', '#465363', '#323d49', '#202831', '#12171d', '#0c1015', '#06080b'] as unknown as MantineColorsTuple,
  vars: {
    dark: {
      '--keel-grid-border': '#465363',
      '--keel-grid-header-bg': '#202831',
      '--keel-focus-ring': '#7fe3f2',
      '--keel-nav-group-color': '#cdd6df',
    },
  },
}

/** Dense data screens: smaller type and spacing, extra-small controls, compact grid rows. */
export const compactPreset: KeelThemeSpec = {
  id: 'compact',
  label: 'Compact',
  radius: 'xs',
  controlSize: 'xs',
  density: 'compact',
  fontSizes: { xs: '0.6875rem', sm: '0.75rem', md: '0.8125rem', lg: '0.9375rem', xl: '1.0625rem' },
  spacing: { xs: '0.375rem', sm: '0.5rem', md: '0.75rem', lg: '1rem', xl: '1.5rem' },
  shell: { headerHeight: 44, navbarWidth: 208 },
  vars: { light: { '--keel-nav-item-height': '30px' }, dark: { '--keel-nav-item-height': '30px' } },
}

/** Touch screens and gloves: larger type, large (≥ 44 px) controls, navigation items and grid rows, rounder corners. */
export const touchPreset: KeelThemeSpec = {
  id: 'touch',
  label: 'Touch',
  radius: 'md',
  controlSize: 'lg',
  density: 'comfortable',
  fontSizes: { xs: '0.8125rem', sm: '0.9375rem', md: '1rem', lg: '1.125rem', xl: '1.25rem' },
  spacing: { xs: '0.625rem', sm: '0.875rem', md: '1.125rem', lg: '1.5rem', xl: '2rem' },
  shell: { headerHeight: 60, navbarWidth: 264 },
  vars: { light: { '--keel-nav-item-height': '48px' }, dark: { '--keel-nav-item-height': '48px' } },
}

export { fluentPreset }

export const builtInPresets: readonly KeelThemeSpec[] = [defaultPreset, industrialDarkPreset, compactPreset, touchPreset, fluentPreset]

const registered = new Map<string, KeelThemeSpec>(builtInPresets.map((p) => [p.id, p]))

/** Is `id` a well-formed preset id (the server applies the same rule to a tenant's default preset)? */
export const isPresetId = (id: unknown): id is string => typeof id === 'string' && /^[a-z][a-z0-9-]{0,39}$/.test(id)

/** Registers (or replaces) an app preset globally; {@link KeelThemeProvider}'s `presets` prop does the same per provider. */
export function registerThemePreset(spec: KeelThemeSpec): void {
  if (!isPresetId(spec.id)) throw new Error(`Invalid theme preset id '${spec.id}': use [a-z][a-z0-9-]*, at most 40 characters.`)
  registered.set(spec.id, spec)
}

/** Every registered preset (built-ins first, then app presets in registration order). */
export const themePresets = (): KeelThemeSpec[] => [...registered.values()]

export const findThemePreset = (id: string | null | undefined, extra: readonly KeelThemeSpec[] = []): KeelThemeSpec | undefined =>
  id ? (extra.find((p) => p.id === id) ?? registered.get(id)) : undefined
