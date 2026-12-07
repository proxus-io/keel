// Theme-token colors of dashboards: thresholds, mappings and fixed colors name Mantine palettes ("green", "red.6") or CSS colors.
// Everything resolves to a CSS value that follows the color scheme and the theme preset.

/** Characters allowed in a raw CSS color (#hex, rgb()/hsl()/oklch(), named colors): nothing that could break out of a declaration. */
const SAFE_CSS_COLOR = /^(#[0-9a-fA-F]{3,8}|(rgb|rgba|hsl|hsla|oklch|oklab|lab|lch)\([0-9a-zA-Z.,%/\s+-]{1,60}\))$/
const TOKEN = /^([a-z]+)(?:\.(\d))?$/
const KEYWORDS = new Set(['transparent', 'currentColor', 'inherit'])

/**
 * The CSS value of a dashboard color: a Mantine palette name ("green" → its filled shade, "red.6" → that shade; a CSS named color
 * such as "orange" still works where the theme has no such palette), a hex / functional CSS color, else `fallback`.
 */
export const themeColor = (token: string | null | undefined, fallback = 'var(--mantine-color-text)'): string => {
  if (!token) return fallback
  const value = token.trim()
  if (KEYWORDS.has(value)) return value
  if (value === 'white' || value === 'black') return `var(--mantine-color-${value})`
  const m = TOKEN.exec(value)
  if (m) return m[2] ? `var(--mantine-color-${m[1]}-${m[2]}, ${m[1]})` : `var(--mantine-color-${m[1]}-filled, ${m[1]})`
  return SAFE_CSS_COLOR.test(value) ? value : fallback
}

/**
 * The CSS value of a dashboard color used for TEXT (values, numbers): a palette name resolves to its `text` variant, which stays readable
 * on the dark surface (a lighter shade there) where the filled shade is too dark; shades and CSS colors as in `themeColor`.
 */
export const themeTextColor = (token: string | null | undefined, fallback = 'var(--mantine-color-text)'): string => {
  const m = token ? TOKEN.exec(token.trim()) : null
  return m && !m[2] ? `var(--mantine-color-${m[1]}-text, ${m[1]})` : themeColor(token, fallback)
}

/** The light (tinted) background of a color: a palette's `light` variant, else the color mixed into the surface. */
export const themeLightColor = (token: string | null | undefined): string => {
  const m = token ? TOKEN.exec(token.trim()) : null
  if (m && !m[2]) return `var(--mantine-color-${m[1]}-light, color-mix(in srgb, ${m[1]} 15%, transparent))`
  return `color-mix(in srgb, ${themeColor(token, 'transparent')} 15%, transparent)`
}

/** Text color that reads on a filled background of `token` (palettes' contrast color; white otherwise). */
export const contrastText = (token: string | null | undefined): string => {
  const m = token ? TOKEN.exec(token.trim()) : null
  return m && !m[2] ? `var(--mantine-color-${m[1]}-contrast, white)` : 'white'
}
