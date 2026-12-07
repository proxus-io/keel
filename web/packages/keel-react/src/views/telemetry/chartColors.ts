import type { MantineTheme } from '@mantine/core'

/** Hues tried after the primary color, in order (only those present in the theme are used). */
const HUES = ['teal', 'orange', 'grape', 'cyan', 'red', 'lime', 'pink', 'blue', 'yellow', 'violet', 'green', 'indigo']

/** Palettes that are surfaces or text, never a series color. */
const NEUTRAL = new Set(['dark', 'gray'])

/**
 * Series colors of telemetry and trend charts from the active theme: the primary palette first, then the theme's other hues, each as a
 * Mantine color variable (follows the color scheme and the preset). A preset or app can pin colors with `--keel-chart-1` … `--keel-chart-N`
 * (e.g. in its `vars`), which win over the derived ones.
 */
export const chartColors = (theme: MantineTheme, count = 8): string[] => {
  const names = [theme.primaryColor, ...HUES.filter((h) => h !== theme.primaryColor)]
    .filter((name) => !NEUTRAL.has(name) && theme.colors[name] !== undefined)
  const base = names.length > 0 ? names : [theme.primaryColor]
  return Array.from({ length: Math.max(1, count) }, (_, i) => {
    const name = base[i % base.length] ?? theme.primaryColor
    return `var(--keel-chart-${i + 1}, var(--mantine-color-${name}-filled))`
  })
}

/** The neutral color of an "others" series. */
export const chartNeutralColor = 'var(--keel-chart-other, var(--mantine-color-gray-6))'

/** Chart text (axes, captions, tooltips): `--keel-chart-font-size`, else the theme's grid header size (a preset sets both). */
export const chartFontSize = 'var(--keel-chart-font-size, var(--keel-grid-header-font-size, var(--mantine-font-size-xs)))'

/** Compact tables next to charts (statistics): the theme's compact grid cell size. */
export const chartTableFontSize = 'var(--keel-grid-font-size-compact, var(--mantine-font-size-xs))'
