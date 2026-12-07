import type { MantineColorShade, MantineColorsTuple, MantineTheme, MantineThemeOverride } from '@mantine/core'
import type { Density } from '../views/list/GridTable'

export type KeelRadius = 'xs' | 'sm' | 'md' | 'lg' | 'xl'
export type KeelControlSize = 'xs' | 'sm' | 'md' | 'lg'
export type KeelColorSchemeChoice = 'light' | 'dark' | 'auto'

/**
 * Font stacks of the allow-list (the server accepts the same ids for tenant branding). They name locally installed fonts only, so no
 * web font is downloaded and no URL can be injected; the last entry is always a generic family.
 */
export const KEEL_FONTS = {
  system: 'system-ui, -apple-system, "Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif',
  inter: 'Inter, "Inter Variable", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif',
  humanist: 'Seravek, "Gill Sans Nova", Ubuntu, Calibri, "DejaVu Sans", source-sans-pro, sans-serif',
  geometric: 'Avenir, Montserrat, Corbel, "URW Gothic", source-sans-pro, sans-serif',
  'neo-grotesque': 'Inter, Roboto, "Helvetica Neue", "Arial Nova", "Nimbus Sans", Arial, sans-serif',
  rounded: 'ui-rounded, "Hiragino Maru Gothic ProN", Quicksand, Comfortaa, Manjari, "Arial Rounded MT", Calibri, sans-serif',
  monospace: 'ui-monospace, "Cascadia Code", "Source Code Pro", Menlo, Consolas, "DejaVu Sans Mono", monospace',
} as const

export type KeelFontId = keyof typeof KEEL_FONTS
export const KEEL_FONT_IDS = Object.keys(KEEL_FONTS) as KeelFontId[]
export const KEEL_RADII: readonly KeelRadius[] = ['xs', 'sm', 'md', 'lg', 'xl']

/** A CSS custom property name (`--keel-*` hooks documented in keel.css, Mantine's `--mantine-*` or a preset's own). */
export type CssVarName = `--${string}`

/** CSS variable overrides of a preset: for both schemes (`variables`) and per color scheme. */
export interface KeelCssVars {
  variables?: Record<CssVarName, string>
  light?: Record<CssVarName, string>
  dark?: Record<CssVarName, string>
}

/** Which tenant branding tokens may refine a preset (all by default). */
export interface KeelBrandable {
  primaryColor?: boolean
  radius?: boolean
  font?: boolean
}

export type KeelSizeScale = Partial<Record<'xs' | 'sm' | 'md' | 'lg' | 'xl', string>>

/**
 * A theme preset: typed design tokens that {@link createKeelTheme} turns into a Mantine theme plus `--keel-*` CSS variables. Every
 * field is optional: what a preset leaves out comes from the app's base theme (so the `default` preset is the app's own look).
 */
export interface KeelThemeSpec {
  /** Stable id (`[a-z][a-z0-9-]*`): persisted per user and usable as a tenant's default preset. */
  id: string
  /** Label shown in the theme menu: an i18n key (`theme.preset.<id>`) is tried first, then this text. */
  label: string
  /** A Mantine color name (`indigo`) or `#rrggbb`; a hex color gets a generated, contrast-checked 10-shade palette (`brand`). */
  primaryColor?: string
  /** Shades of a named primary color used for filled surfaces (defaults to the base theme's). */
  primaryShade?: { light: MantineColorShade; dark: MantineColorShade }
  radius?: KeelRadius
  font?: KeelFontId
  /** Mantine `scale` (multiplies every rem value). */
  scale?: number
  fontSizes?: KeelSizeScale
  spacing?: KeelSizeScale
  lineHeights?: KeelSizeScale
  /** Radius scale (`defaultRadius` picks one of it). */
  radii?: KeelSizeScale
  /** Shadow scale; values may be CSS variables to differ per color scheme. */
  shadows?: KeelSizeScale
  /** A preset's own font stack (local fonts only); `font` (an allow-listed id) and the tenant's font win over it. */
  fontFamily?: string
  fontFamilyMonospace?: string
  headings?: MantineThemeOverride['headings']
  /** Extra or replaced Mantine palettes (e.g. a preset's own brand ramp named by `primaryColor`). */
  colors?: Record<string, MantineColorsTuple>
  /** Default size of buttons, inputs and action icons. */
  controlSize?: KeelControlSize
  /** Default row density of list grids (an explicit user choice in the grid toolbar still wins). */
  density?: Density
  /** Forces a color scheme (e.g. a control-room theme is always dark); the scheme menu is then disabled. */
  forceColorScheme?: 'light' | 'dark'
  /** Replaces Mantine's `dark` palette (surfaces and text of the dark scheme: 0 = text … 7 = body). */
  dark?: MantineColorsTuple
  /** Header height and navbar width of the shell (px). */
  shell?: { headerHeight?: number; navbarWidth?: number }
  /** CSS variables of the preset; a function receives the composed theme (e.g. to derive variables from a tenant's primary palette). */
  vars?: KeelCssVars | ((theme: MantineTheme) => KeelCssVars)
  /** Further Mantine component overrides (defaultProps, classNames, styles, vars), deep-merged over the generated ones. */
  components?: MantineThemeOverride['components']
  /** Any other Mantine theme override, merged after everything above (before tenant branding). */
  mantine?: MantineThemeOverride
  /**
   * The preset's own stylesheet. While the preset is active, KeelThemeProvider sets `data-keel-theme="<id>"` on `<html>` and injects
   * this CSS wrapped in `@scope ([data-keel-theme='<id>']) to ([data-keel-theme]:not([data-keel-theme='<id>']))`, so rules apply only
   * under that preset (also inside a ThemePreview of it) and are removed when another preset is chosen. Write selectors relative to
   * the scope (`:scope .mantine-Button-root`); the scope root carries `data-mantine-color-scheme` (`:scope[data-mantine-color-scheme='dark'] …`).
   */
  stylesheet?: string
  /** Tenant branding tokens that refine this preset (default: all of them). */
  brandable?: KeelBrandable
}

/** Tenant branding tokens that refine the active preset (validated on the server; see `GET /api/branding`). */
export interface KeelBrandingTokens {
  primaryColor?: string | null
  radius?: KeelRadius | null
  font?: KeelFontId | null
}
