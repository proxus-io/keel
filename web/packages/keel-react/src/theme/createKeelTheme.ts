import {
  createTheme,
  DEFAULT_THEME,
  mergeMantineTheme,
  mergeThemeOverrides,
  type CSSVariablesResolver,
  type MantineTheme,
  type MantineThemeOverride,
} from '@mantine/core'
import type { Density } from '../views/list/GridTable'
import { GENERATED_PRIMARY_SHADE, generatePalette, HEX_COLOR } from './color'
import { KEEL_FONTS, KEEL_RADII, type KeelBrandingTokens, type KeelCssVars, type KeelFontId, type KeelRadius, type KeelThemeSpec } from './spec'

/** Name of the generated palette of a hex primary color. */
export const BRAND_COLOR = 'brand'

/** A composed theme: the Mantine theme override, the `--keel-*` variables and the shell / grid settings of the preset. */
export interface ResolvedKeelTheme {
  spec: KeelThemeSpec
  theme: MantineThemeOverride
  cssVariablesResolver: CSSVariablesResolver
  forceColorScheme?: 'light' | 'dark'
  density?: Density
  headerHeight: number
  navbarWidth: number
}

const controlComponents = ['Button', 'ActionIcon', 'TextInput', 'NumberInput', 'Select', 'MultiSelect', 'Textarea', 'PasswordInput', 'DateInput', 'DateTimePicker', 'SegmentedControl', 'Checkbox', 'Switch'] as const

const isRadius = (v: unknown): v is KeelRadius => typeof v === 'string' && (KEEL_RADII as readonly string[]).includes(v)
const isFont = (v: unknown): v is KeelFontId => typeof v === 'string' && Object.hasOwn(KEEL_FONTS, v)

/**
 * The Mantine override of one preset + branding (no base): only what they define. Invalid branding values are ignored, and so are the
 * tokens the preset does not let branding refine (`brandable`).
 *
 * Precedence (later wins): the app's base theme < the preset's tokens (colors, radius, fonts, scales, control size) < the preset's
 * `components` < the preset's `mantine` override < the tenant's branding tokens.
 */
export function keelThemeOverride(spec: KeelThemeSpec, branding: KeelBrandingTokens | null = null): MantineThemeOverride {
  let override: MantineThemeOverride = { other: { keelTheme: spec.id } }
  const brandable = { primaryColor: true, radius: true, font: true, ...spec.brandable }
  const tenantPrimary = brandable.primaryColor && branding?.primaryColor && HEX_COLOR.test(branding.primaryColor) ? branding.primaryColor : null
  if (spec.colors) override.colors = { ...spec.colors }
  const primary = tenantPrimary ?? spec.primaryColor
  if (primary && HEX_COLOR.test(primary)) {
    override.colors = { ...override.colors, [BRAND_COLOR]: generatePalette(primary) }
    override.primaryColor = BRAND_COLOR
    override.primaryShade = { light: GENERATED_PRIMARY_SHADE.light, dark: GENERATED_PRIMARY_SHADE.dark }
  } else if (primary) {
    override.primaryColor = primary
    if (spec.primaryShade) override.primaryShade = spec.primaryShade
  }
  if (spec.dark) override.colors = { ...override.colors, dark: spec.dark }
  const radius = brandable.radius && isRadius(branding?.radius) ? branding.radius : spec.radius
  if (radius) override.defaultRadius = radius
  if (spec.fontFamily) {
    override.fontFamily = spec.fontFamily
    override.headings = { fontFamily: spec.fontFamily }
  }
  if (spec.fontFamilyMonospace) override.fontFamilyMonospace = spec.fontFamilyMonospace
  if (spec.headings) override.headings = { ...override.headings, ...spec.headings }
  const font = brandable.font && isFont(branding?.font) ? branding.font : spec.font
  if (font) {
    override.fontFamily = KEEL_FONTS[font]
    override.headings = { ...override.headings, fontFamily: KEEL_FONTS[font] }
  }
  if (spec.scale) override.scale = spec.scale
  if (spec.fontSizes) override.fontSizes = spec.fontSizes
  if (spec.spacing) override.spacing = spec.spacing
  if (spec.lineHeights) override.lineHeights = spec.lineHeights
  if (spec.radii) override.radius = spec.radii
  if (spec.shadows) override.shadows = spec.shadows
  if (spec.controlSize) {
    const size = spec.controlSize
    override.components = Object.fromEntries(controlComponents.map((c) => [c, { defaultProps: { size } }]))
  }
  if (spec.components) override = mergeThemeOverrides(override, { components: spec.components })
  if (spec.mantine) override = mergeThemeOverrides(override, spec.mantine)
  // Branding is applied last, also over the preset's own `mantine` override.
  if (tenantPrimary) {
    override.primaryColor = BRAND_COLOR
    override.primaryShade = { light: GENERATED_PRIMARY_SHADE.light, dark: GENERATED_PRIMARY_SHADE.dark }
  }
  if (brandable.radius && isRadius(branding?.radius)) override.defaultRadius = branding.radius
  if (brandable.font && isFont(branding?.font)) {
    override.fontFamily = KEEL_FONTS[branding.font]
    override.headings = { ...override.headings, fontFamily: KEEL_FONTS[branding.font] }
  }
  return override
}

/** The CSS variables a spec defines (its `vars`, evaluated against the composed theme when they are a function). */
export const specVars = (spec: KeelThemeSpec, theme: MantineTheme): KeelCssVars => (typeof spec.vars === 'function' ? spec.vars(theme) : (spec.vars ?? {}))

/** `--keel-*` (and the preset's other) variables of a spec over the defaults documented in keel.css (light / dark aware). */
export function keelCssVariables(spec: KeelThemeSpec, headerHeight: number, navbarWidth: number): CSSVariablesResolver {
  return (theme) => {
    const vars = specVars(spec, theme)
    return {
      variables: {
        '--keel-header-height': `${headerHeight}px`,
        '--keel-navbar-width': `${navbarWidth}px`,
        ...vars.variables,
      },
      light: { ...vars.light },
      dark: { ...vars.dark },
    }
  }
}

/**
 * Composes the app's base theme, a preset and the tenant's branding tokens (later wins, branding last) into a Mantine theme and the
 * `--keel-*` variables. Pure: the same inputs give the same theme (tests check every preset's contrast through it).
 */
export function createKeelTheme(spec: KeelThemeSpec, options: { base?: MantineThemeOverride; branding?: KeelBrandingTokens | null } = {}): ResolvedKeelTheme {
  const theme = createTheme(mergeThemeOverrides(options.base ?? {}, keelThemeOverride(spec, options.branding ?? null)))
  const headerHeight = spec.shell?.headerHeight ?? 48
  const navbarWidth = spec.shell?.navbarWidth ?? 220
  return {
    spec,
    theme,
    cssVariablesResolver: keelCssVariables(spec, headerHeight, navbarWidth),
    forceColorScheme: spec.forceColorScheme,
    density: spec.density,
    headerHeight,
    navbarWidth,
  }
}

/** The full Mantine theme (defaults applied) of a composed override: what MantineProvider renders with. */
export const fullTheme = (override: MantineThemeOverride): MantineTheme => mergeMantineTheme(DEFAULT_THEME, override)
