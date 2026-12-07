import type { MantineColorsTuple } from '@mantine/core'
import type { KeelThemeSpec } from '../spec'
import { fluentComponents } from './components'
import { controlsCss } from './styles/controls'
import { keelCss } from './styles/keel'
import { kanbanCss } from './styles/kanban'
import { alarmsCss } from './styles/alarms'
import { surfacesCss } from './styles/surfaces'
import { borderRadius, brandPalette, darkPalette, fontFamilyBase, fontFamilyMonospace, fontSize, lineHeight, spacing, statusPalettes, typeRamp } from './tokens'
import { fluentVars } from './vars'

const tuple = (colors: readonly string[]) => colors as unknown as MantineColorsTuple
const heading = ([size, height, weight]: readonly [string, string, number]) => ({ fontSize: size, lineHeight: height, fontWeight: String(weight) })

/**
 * Microsoft Fluent 2 (web): Fluent's tokens (see ./tokens) for color, type ramp, control sizes (24 / 32 / 40 px, medium by default),
 * spacing, radii, elevation, strokes and motion, in light and dark (webLightTheme / webDarkTheme), plus Fluent's component anatomy and
 * states (./styles). Tenant branding: a primary color re-hues the whole brand ramp (same luminance per step, so contrast is kept);
 * a radius changes the default corner radius; a font replaces the family while Fluent's type ramp (sizes, line heights, weights) stays.
 */
export const fluentPreset: KeelThemeSpec = {
  id: 'fluent',
  label: 'Fluent',
  primaryColor: 'fluent',
  primaryShade: { light: 6, dark: 7 },
  colors: {
    fluent: tuple(brandPalette),
    ...Object.fromEntries(Object.entries(statusPalettes).map(([name, colors]) => [name, tuple(colors)])),
  },
  dark: tuple(darkPalette),
  radius: 'sm',
  radii: { xs: borderRadius.small, sm: borderRadius.medium, md: borderRadius.large, lg: borderRadius.xLarge, xl: borderRadius.x2Large },
  fontFamily: fontFamilyBase,
  fontFamilyMonospace,
  headings: {
    fontWeight: '600',
    sizes: {
      h1: heading(typeRamp.title2),
      h2: heading(typeRamp.title3),
      h3: heading(typeRamp.subtitle1),
      h4: heading(typeRamp.subtitle2),
      h5: heading(typeRamp.body1Strong),
      h6: heading(typeRamp.caption1Strong),
    },
  },
  // Caption1 12 / Body1 14 (body text and controls) / Subtitle2 16 / Subtitle1 20.
  fontSizes: { xs: fontSize.base200, sm: fontSize.base300, md: fontSize.base300, lg: fontSize.base400, xl: fontSize.base500 },
  lineHeights: { xs: lineHeight.base200, sm: lineHeight.base300, md: lineHeight.base300, lg: lineHeight.base400, xl: lineHeight.base500 },
  spacing: { xs: spacing.s, sm: spacing.m, md: spacing.l, lg: spacing.xl, xl: spacing.xxl },
  shadows: { xs: 'var(--fluent-shadow2)', sm: 'var(--fluent-shadow4)', md: 'var(--fluent-shadow8)', lg: 'var(--fluent-shadow16)', xl: 'var(--fluent-shadow64)' },
  density: 'comfortable',
  shell: { headerHeight: 48, navbarWidth: 260 },
  vars: fluentVars,
  components: fluentComponents,
  mantine: { respectReducedMotion: true, cursorType: 'pointer', focusRing: 'auto', white: '#ffffff', black: '#242424' },
  stylesheet: controlsCss + surfacesCss + keelCss + kanbanCss + alarmsCss,
}
