import type { MantineColorShade, MantineColorsTuple } from '@mantine/core'

/** `#rrggbb` (the only color format branding accepts; `#rgb` is expanded by {@link parseHex} for app presets). */
export const HEX_COLOR = /^#[0-9a-fA-F]{6}$/

export type Rgb = readonly [number, number, number]

/** Parses `#rgb` / `#rrggbb` (case-insensitive) into 0–255 channels; null for anything else. */
export const parseHex = (value: string): Rgb | null => {
  const m = /^#([0-9a-f]{3}|[0-9a-f]{6})$/i.exec(value.trim())
  if (!m) return null
  const hex = m[1]!.length === 3 ? [...m[1]!].map((c) => c + c).join('') : m[1]!
  return [parseInt(hex.slice(0, 2), 16), parseInt(hex.slice(2, 4), 16), parseInt(hex.slice(4, 6), 16)]
}

export const toHex = ([r, g, b]: Rgb): string =>
  '#' + [r, g, b].map((c) => Math.round(Math.min(255, Math.max(0, c))).toString(16).padStart(2, '0')).join('')

const linear = (channel: number): number => {
  const c = channel / 255
  return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
}

/** WCAG 2.x relative luminance (0 = black, 1 = white). */
export const relativeLuminance = ([r, g, b]: Rgb): number => 0.2126 * linear(r) + 0.7152 * linear(g) + 0.0722 * linear(b)

/** WCAG 2.x contrast ratio of two colors (1–21); AA needs 4.5 for normal text and 3 for large text and UI components. */
export const contrastRatio = (a: string | Rgb, b: string | Rgb): number => {
  const ca = typeof a === 'string' ? parseHex(a) : a
  const cb = typeof b === 'string' ? parseHex(b) : b
  if (!ca || !cb) throw new Error(`Not a hex color: ${String(ca ? b : a)}`)
  const [hi, lo] = [relativeLuminance(ca), relativeLuminance(cb)].sort((x, y) => y - x) as [number, number]
  return (hi + 0.05) / (lo + 0.05)
}

const rgbToHsl = ([r, g, b]: Rgb): [number, number, number] => {
  const [rr, gg, bb] = [r / 255, g / 255, b / 255]
  const max = Math.max(rr, gg, bb)
  const min = Math.min(rr, gg, bb)
  const l = (max + min) / 2
  if (max === min) return [0, 0, l]
  const d = max - min
  const s = l > 0.5 ? d / (2 - max - min) : d / (max + min)
  const h = max === rr ? (gg - bb) / d + (gg < bb ? 6 : 0) : max === gg ? (bb - rr) / d + 2 : (rr - gg) / d + 4
  return [h / 6, s, l]
}

const hslToRgb = (h: number, s: number, l: number): Rgb => {
  if (s === 0) return [l * 255, l * 255, l * 255]
  const q = l < 0.5 ? l * (1 + s) : l + s - l * s
  const p = 2 * l - q
  const channel = (t: number) => {
    const x = t < 0 ? t + 1 : t > 1 ? t - 1 : t
    if (x < 1 / 6) return p + (q - p) * 6 * x
    if (x < 1 / 2) return q
    if (x < 2 / 3) return p + (q - p) * (2 / 3 - x) * 6
    return p
  }
  return [channel(h + 1 / 3) * 255, channel(h) * 255, channel(h - 1 / 3) * 255]
}

/**
 * Target relative luminance of the 10 shades. Fixed targets make every generated palette equally accessible whatever the hue:
 * shade 6 (light-scheme filled) and 7 (dark-scheme filled) carry white text at ≥ 4.5:1, shade 4 (dark-scheme links) reads at ≥ 4.5:1
 * on dark surfaces, shade 9 reads on shade 1 (light variants) and shade 0 on the darkened dark-scheme light variant.
 */
export const SHADE_LUMINANCE = [0.9, 0.78, 0.6, 0.45, 0.33, 0.24, 0.16, 0.1, 0.065, 0.04] as const

/** Shade indexes the generated palettes use for filled surfaces (white text): Mantine `primaryShade`. */
export const GENERATED_PRIMARY_SHADE: { readonly light: MantineColorShade; readonly dark: MantineColorShade } = { light: 6, dark: 7 }

/** The color with `rgb`'s hue and saturation whose luminance is `target` (bisection on HSL lightness: luminance is monotonic in it). */
const withLuminance = (rgb: Rgb, target: number): Rgb => {
  const [h, s] = rgbToHsl(rgb)
  let lo = 0
  let hi = 1
  for (let i = 0; i < 40; i++) {
    const mid = (lo + hi) / 2
    if (relativeLuminance(hslToRgb(h, s, mid)) < target) lo = mid
    else hi = mid
  }
  return hslToRgb(h, s, (lo + hi) / 2)
}

/** Colors with `hex`'s hue and saturation at each target relative luminance (e.g. a preset's own brand ramp re-hued for a tenant). */
export const rampWithLuminance = (hex: string, targets: readonly number[]): string[] => {
  const rgb = parseHex(hex)
  if (!rgb) throw new Error(`Not a hex color: ${hex}`)
  return targets.map((target) => toHex(withLuminance(rgb, target)))
}

/**
 * A 10-shade Mantine palette from a brand color: hue and saturation are kept, lightness is solved per shade for
 * {@link SHADE_LUMINANCE}. The brand color itself becomes shade 6 when it already carries white text at AA and fits between shades 5
 * and 7, so a compliant brand color is used exactly.
 */
export const generatePalette = (hex: string): MantineColorsTuple => {
  const rgb = parseHex(hex)
  if (!rgb) throw new Error(`Not a hex color: ${hex}`)
  const shades = rampWithLuminance(hex, SHADE_LUMINANCE)
  const y = relativeLuminance(rgb)
  if (contrastRatio(rgb, [255, 255, 255]) >= 4.5 && y >= SHADE_LUMINANCE[7] && y <= SHADE_LUMINANCE[5]) shades[6] = toHex(rgb)
  return shades as unknown as MantineColorsTuple
}

/** Mantine's `darken(color, alpha)` for hex colors (used to compute the dark-scheme light-variant background in checks). */
export const darkenHex = (hex: string, amount: number): string => {
  const rgb = parseHex(hex)
  if (!rgb) throw new Error(`Not a hex color: ${hex}`)
  return toHex([rgb[0] * (1 - amount), rgb[1] * (1 - amount), rgb[2] * (1 - amount)])
}
