// Chart colors from the active Mantine theme. Canvas charts (uPlot, ECharts) cannot read CSS variables, so the theme's values
// (`--keel-chart-N`, `--mantine-color-*`) are resolved to concrete colors through a probe element, again whenever the color
// scheme, the preset or the kiosk scheme changes.

import { useMantineTheme, type MantineTheme } from '@mantine/core'
import { useSyncExternalStore } from 'react'
import { chartColors, chartNeutralColor } from '../../views/telemetry/chartColors'

export interface ChartTheme {
  scheme: 'light' | 'dark'
  text: string
  /** Axis / secondary text. */
  dimmed: string
  /** Grid lines (`--keel-chart-grid`: a subtle hairline). */
  grid: string
  /** Unfilled tracks of gauges and bars (`--keel-chart-track`). */
  track: string
  border: string
  surface: string
  fontFamily: string
  /** Axis / tooltip font size in px. */
  fontSize: number
  /** Series colors (resolved). */
  series: string[]
  other: string
  /** Resolves any CSS color (also `var(...)`) to a concrete color. */
  resolve: (css: string) => string
}

const ATTRS = ['data-mantine-color-scheme', 'data-keel-kiosk-scheme', 'style', 'class']

const subscribeScheme = (cb: () => void): (() => void) => {
  if (typeof MutationObserver === 'undefined' || typeof document === 'undefined') return () => {}
  const mo = new MutationObserver(cb)
  mo.observe(document.documentElement, { attributes: true, attributeFilter: ATTRS })
  return () => mo.disconnect()
}

const schemeSnapshot = (): string => {
  if (typeof document === 'undefined') return 'light'
  const el = document.documentElement
  return `${el.getAttribute('data-mantine-color-scheme') ?? 'light'}|${el.getAttribute('style') ?? ''}`
}

/** The document's color scheme (+ inline style vars): changes re-theme the charts. */
export const useSchemeKey = (): string => useSyncExternalStore(subscribeScheme, schemeSnapshot, () => 'light|')

const cache = new Map<string, string>()
let probe: HTMLElement | null = null

/** A concrete CSS color for `css` in the document's current theme (cached per scheme key). */
export const resolveCssColor = (css: string, schemeKey: string): string => {
  if (typeof document === 'undefined' || typeof getComputedStyle === 'undefined') return css
  const key = `${schemeKey}\u0000${css}`
  const hit = cache.get(key)
  if (hit) return hit
  if (!probe || !probe.isConnected) {
    probe = document.createElement('span')
    probe.setAttribute('aria-hidden', 'true')
    probe.style.cssText = 'position:absolute;width:0;height:0;overflow:hidden;visibility:hidden;pointer-events:none'
    document.body.appendChild(probe)
  }
  probe.style.color = ''
  probe.style.color = css
  const value = getComputedStyle(probe).color || css
  if (cache.size > 2000) cache.clear()
  cache.set(key, value)
  return value
}

/** Builds the chart theme (pure apart from the probe). */
export const buildChartTheme = (theme: MantineTheme, schemeKey: string, count = 12): ChartTheme => {
  const resolve = (css: string) => resolveCssColor(css, `${schemeKey}|${theme.primaryColor}`)
  const scheme = schemeKey.startsWith('dark') ? 'dark' : 'light'
  const fontSize = (() => {
    if (typeof document === 'undefined') return 12
    const v = getComputedStyle(document.documentElement).getPropertyValue('--keel-chart-font-size').trim()
    const px = Number.parseFloat(v)
    return Number.isFinite(px) && v.endsWith('px') ? px : 12
  })()
  return {
    scheme,
    text: resolve('var(--mantine-color-text)'),
    dimmed: resolve('var(--keel-chart-axis, var(--mantine-color-dimmed))'),
    grid: resolve('var(--keel-chart-grid, var(--mantine-color-default-border))'),
    track: resolve('var(--keel-chart-track, var(--mantine-color-default-border))'),
    border: resolve('var(--mantine-color-default-border)'),
    surface: resolve('var(--mantine-color-body)'),
    fontFamily: theme.fontFamily ?? 'system-ui, sans-serif',
    fontSize,
    series: chartColors(theme, count).map(resolve),
    other: resolve(chartNeutralColor),
    resolve,
  }
}

/** The chart theme of the current Mantine theme and color scheme. */
export const useChartTheme = (count = 12): ChartTheme => {
  const theme = useMantineTheme()
  const schemeKey = useSchemeKey()
  return buildChartTheme(theme, schemeKey, count)
}

/** Mixes two resolved colors (`rgb()` / `#rrggbb`): `amount` of `b` into `a`; `a` unchanged when either cannot be parsed. */
export const mixColors = (a: string, b: string, amount: number): string => {
  const x = rgbOf(a)
  const y = rgbOf(b)
  if (!x || !y) return a
  return `rgb(${x.map((c, i) => Math.round(c + (y[i]! - c) * amount)).join(', ')})`
}

/** Channels of a resolved `rgb()` / `#rrggbb` color (null otherwise). */
export const rgbOf = (color: string): [number, number, number] | null => {
  const rgb = /^rgba?\((\d+(?:\.\d+)?)[, ]+(\d+(?:\.\d+)?)[, ]+(\d+(?:\.\d+)?)/.exec(color)
  if (rgb) return [Number(rgb[1]), Number(rgb[2]), Number(rgb[3])]
  const hex = /^#([0-9a-f]{6})$/i.exec(color)
  if (!hex) return null
  const n = Number.parseInt(hex[1]!, 16)
  return [(n >> 16) & 255, (n >> 8) & 255, n & 255]
}

/** `rgb(r, g, b)` / `#rrggbb` with an alpha (fills, threshold areas). */
export const withAlpha = (color: string, alpha: number): string => {
  const rgb = /^rgba?\((\d+)[, ]+(\d+)[, ]+(\d+)/.exec(color)
  if (rgb) return `rgba(${rgb[1]}, ${rgb[2]}, ${rgb[3]}, ${alpha})`
  const hex = /^#([0-9a-f]{6})$/i.exec(color)
  if (hex) {
    const n = Number.parseInt(hex[1]!, 16)
    return `rgba(${(n >> 16) & 255}, ${(n >> 8) & 255}, ${n & 255}, ${alpha})`
  }
  return color
}
