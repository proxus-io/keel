// WCAG contrast of a filled tile (stat background mode): picks white or dark text and, when neither reaches AA (4.5:1), darkens the
// fill until white text does. Works on resolved `rgb()` / `#rrggbb` colors (see chartTheme.resolve).

import { rgbOf } from '../charts/chartTheme'

const parse = rgbOf

const channel = (c: number): number => {
  const s = c / 255
  return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4
}

const luminance = ([r, g, b]: [number, number, number]): number => 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b)

/** WCAG contrast ratio of two luminances. */
const ratio = (a: number, b: number): number => (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05)

const DARK_TEXT: [number, number, number] = [26, 27, 30]
export const AA = 4.5

/** Contrast ratio of two resolved colors (null when either cannot be parsed). */
export const contrastRatio = (a: string, b: string): number | null => {
  const x = parse(a)
  const y = parse(b)
  return x && y ? ratio(luminance(x), luminance(y)) : null
}

/** A fill and a text color on it with at least AA contrast; `fill` must be a resolved color (else returned as is with white). */
export const readableFill = (fill: string): { background: string; text: string } => {
  const rgb = parse(fill)
  if (!rgb) return { background: fill, text: 'white' }
  if (ratio(luminance(rgb), 1) >= AA) return { background: fill, text: 'white' }
  if (ratio(luminance(rgb), luminance(DARK_TEXT)) >= 7) return { background: fill, text: `rgb(${DARK_TEXT.join(', ')})` }
  for (let k = 0.92; k > 0.3; k -= 0.04) {
    const darker: [number, number, number] = [rgb[0] * k, rgb[1] * k, rgb[2] * k]
    if (ratio(luminance(darker), 1) >= AA) return { background: `rgb(${darker.map(Math.round).join(', ')})`, text: 'white' }
  }
  return { background: `rgb(${rgb.map((c) => Math.round(c * 0.3)).join(', ')})`, text: 'white' }
}
