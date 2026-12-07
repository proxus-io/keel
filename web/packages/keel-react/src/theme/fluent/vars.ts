import type { MantineTheme } from '@mantine/core'
import { BRAND_COLOR } from '../createKeelTheme'
import type { CssVarName, KeelCssVars } from '../spec'
import {
  borderRadius,
  brandTokens,
  brandWeb,
  controlHeight,
  duration,
  curve,
  fluentBrandRamp,
  neutralTokens,
  shadow,
  shadowSteps,
  strokeWidth,
  type BrandRamp,
  type ShadowToken,
} from './tokens'

type Scheme = 'light' | 'dark'
type Vars = Record<CssVarName, string>

/** `var(--fluent-<token>)`: how the preset's styles and component overrides reference a Fluent token. */
export const fv = (token: string): string => `var(--fluent-${token})`

/** The brand ramp in use: Fluent's own, or the tenant's primary color re-hued onto it (see {@link fluentBrandRamp}). */
export function activeBrandRamp(theme: MantineTheme): BrandRamp {
  if (theme.primaryColor !== BRAND_COLOR) return brandWeb
  const tenant = theme.colors[BRAND_COLOR]?.[6]
  return tenant ? fluentBrandRamp(tenant) : brandWeb
}

function schemeVars(scheme: Scheme, ramp: BrandRamp): Vars {
  const vars: Vars = {}
  for (const [name, value] of Object.entries(neutralTokens[scheme])) vars[`--fluent-${name}`] = value
  for (const [name, step] of Object.entries(brandTokens[scheme])) vars[`--fluent-${name}`] = ramp[step]
  for (const token of Object.keys(shadowSteps) as ShadowToken[]) vars[`--fluent-${token}`] = shadow(token, scheme)
  const danger = scheme === 'light' ? 'colorStatusDangerForeground1' : 'colorPaletteRedForeground1'
  return {
    ...vars,
    // Mantine's semantic variables mapped onto Fluent tokens (every Mantine component reads these).
    '--mantine-color-body': fv('colorNeutralBackground1'),
    '--mantine-color-text': fv('colorNeutralForeground1'),
    '--mantine-color-dimmed': fv('colorNeutralForeground3'),
    '--mantine-color-placeholder': fv('colorNeutralForeground4'),
    '--mantine-color-anchor': fv('colorBrandForegroundLink'),
    '--mantine-color-error': fv(danger),
    '--mantine-color-default': fv('colorNeutralBackground1'),
    '--mantine-color-default-hover': fv('colorNeutralBackground1Hover'),
    '--mantine-color-default-color': fv('colorNeutralForeground1'),
    '--mantine-color-default-border': fv('colorNeutralStroke1'),
    '--mantine-color-disabled': fv('colorNeutralBackgroundDisabled'),
    '--mantine-color-disabled-color': fv('colorNeutralForegroundDisabled'),
    '--mantine-color-disabled-border': fv('colorNeutralStrokeDisabled'),
    '--mantine-primary-color-filled': fv('colorBrandBackground'),
    '--mantine-primary-color-filled-hover': fv('colorBrandBackgroundHover'),
    '--mantine-primary-color-light': fv('colorBrandBackground2'),
    '--mantine-primary-color-light-hover': fv('colorBrandBackground2Hover'),
    '--mantine-primary-color-light-color': fv('colorBrandForeground2'),
    '--mantine-primary-color-contrast': fv('colorNeutralForegroundOnBrand'),
    // Keel's own hooks (keel.css).
    '--keel-grid-border': fv('colorNeutralStroke2'),
    '--keel-grid-header-bg': fv('colorNeutralBackground1'),
    '--keel-grid-group-bg': fv('colorNeutralBackground2'),
    '--keel-grid-row-selected': fv('colorSubtleBackgroundSelected'),
    '--keel-grid-pinned-bg': fv('colorNeutralBackground1'),
    '--keel-grid-pinned-shadow': fv('colorNeutralShadowAmbient'),
    '--keel-grid-resize-color': fv('colorBrandStroke1'),
    '--keel-grid-footer-bg': fv('colorNeutralBackground2'),
    '--keel-focus-ring': fv('colorStrokeFocus2'),
    '--keel-nav-group-color': fv('colorNeutralForeground3'),
    '--keel-nav-active-color': fv('colorNeutralForeground1'),
    '--keel-nav-active-bg': fv('colorNeutralBackground4Selected'),
  }
}

/** Scheme-independent variables: shape, motion and type tokens, and Keel's size hooks at Fluent's medium size. */
const commonVars: Vars = {
  '--fluent-borderRadiusSmall': borderRadius.small,
  '--fluent-borderRadiusMedium': borderRadius.medium,
  '--fluent-borderRadiusLarge': borderRadius.large,
  '--fluent-borderRadiusXLarge': borderRadius.xLarge,
  '--fluent-borderRadiusCircular': borderRadius.circular,
  '--fluent-strokeWidthThin': strokeWidth.thin,
  '--fluent-strokeWidthThick': strokeWidth.thick,
  '--fluent-strokeWidthThicker': strokeWidth.thicker,
  '--fluent-durationFaster': duration.faster,
  '--fluent-durationFast': duration.fast,
  '--fluent-durationNormal': duration.normal,
  '--fluent-durationGentle': duration.gentle,
  '--fluent-curveDecelerateMid': curve.decelerateMid,
  '--fluent-curveAccelerateMid': curve.accelerateMid,
  '--fluent-curveEasyEase': curve.easyEase,
  '--fluent-controlHeightSmall': controlHeight.small,
  '--fluent-controlHeightMedium': controlHeight.medium,
  '--fluent-controlHeightLarge': controlHeight.large,
  '--keel-grid-font-size': '14px',
  '--keel-grid-font-size-compact': '12px',
  '--keel-grid-header-font-size': '14px',
  '--keel-grid-radius': borderRadius.medium,
  '--keel-nav-item-height': '40px',
}

/** The preset's CSS variables: every Fluent token as `--fluent-*` plus Mantine's and Keel's variables mapped onto them. */
export function fluentVars(theme: MantineTheme): KeelCssVars {
  const ramp = activeBrandRamp(theme)
  return { variables: { ...commonVars }, light: schemeVars('light', ramp), dark: schemeVars('dark', ramp) }
}
