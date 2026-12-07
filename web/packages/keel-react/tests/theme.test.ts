import { createTheme, defaultCssVariablesResolver, type MantineThemeOverride } from '@mantine/core'
import { describe, expect, it } from 'vitest'
import { emptyBrandingTokens, validateBrandingTokens } from '../src/branding/branding'
import { contrastRatio, generatePalette, GENERATED_PRIMARY_SHADE, parseHex, relativeLuminance, SHADE_LUMINANCE, type Rgb } from '../src/theme/color'
import { BRAND_COLOR, createKeelTheme, fullTheme, type ResolvedKeelTheme } from '../src/theme/createKeelTheme'
import { effectivePreset } from '../src/theme/KeelThemeProvider'
import { builtInPresets, findThemePreset, registerThemePreset, themePresets } from '../src/theme/presets'
import { KEEL_FONTS } from '../src/theme/spec'

/** The base theme of the sample apps (indigo, shade 7): the `default` preset keeps the app's own base, so it is checked over this one. */
const appBase: MantineThemeOverride = createTheme({ primaryColor: 'indigo', primaryShade: { light: 7, dark: 7 }, defaultRadius: 'sm' })

type Scheme = 'light' | 'dark'

/** Every CSS variable MantineProvider + KeelThemeProvider set for one scheme, plus keel.css's defaults and readable `dimmed` override. */
function variables(resolved: ResolvedKeelTheme, scheme: Scheme): Record<string, string> {
  const theme = fullTheme(resolved.theme)
  const base = defaultCssVariablesResolver(theme)
  const extra = resolved.cssVariablesResolver(theme)
  // Mirrors keel.css (`:root` defaults and the per-scheme `dimmed` override).
  const keelRoot = {
    '--keel-nav-group-color': 'var(--mantine-color-dimmed)',
    '--keel-nav-active-color': 'var(--mantine-primary-color-9)',
    '--keel-nav-active-bg': 'var(--mantine-primary-color-0)',
  }
  const keelScheme: Record<Scheme, Record<string, string>> = {
    light: { '--mantine-color-dimmed': 'var(--mantine-color-gray-7)' },
    dark: { '--mantine-color-dimmed': 'var(--mantine-color-dark-1)' },
  }
  return { ...base.variables, ...base[scheme], ...keelRoot, ...keelScheme[scheme], ...extra.variables, ...extra[scheme] }
}

/** Resolves a variable (following `var(--x)` references) to an opaque color; translucent colors are composited over `backdrop`. */
function color(vars: Record<string, string>, value: string, backdrop?: Rgb): Rgb {
  const v = value.trim()
  const ref = /^var\((--[\w-]+)\)$/.exec(v)
  if (ref) {
    const next = vars[ref[1]!]
    if (next === undefined) throw new Error(`Unresolved ${ref[1]}`)
    return color(vars, next, backdrop)
  }
  const hex = parseHex(v)
  if (hex) return hex
  const rgba = /^rgba?\(([^)]+)\)$/.exec(v)
  if (!rgba) throw new Error(`Not a color: ${v}`)
  const [r, g, b, a = 1] = rgba[1]!.split(',').map((x) => Number(x.trim()))
  const under = backdrop ?? [255, 255, 255]
  return [r!, g!, b!].map((c, i) => Math.round(c * a + under[i]! * (1 - a))) as unknown as Rgb
}

/** Text / background pairs that must reach WCAG AA (4.5:1, normal-size text). */
const textPairs: readonly (readonly [label: string, text: string, background: string])[] = [
  ['body text', '--mantine-color-text', '--mantine-color-body'],
  ['dimmed text', '--mantine-color-dimmed', '--mantine-color-body'],
  ['link', '--mantine-color-anchor', '--mantine-color-body'],
  ['filled button', '--mantine-color-white', '--mantine-primary-color-filled'],
  ['light button', '--mantine-primary-color-light-color', '--mantine-primary-color-light'],
  ['default button', '--mantine-color-default-color', '--mantine-color-default'],
  ['nav group caption', '--keel-nav-group-color', '--mantine-color-body'],
]

function contrastFailures(resolved: ResolvedKeelTheme, schemes: readonly Scheme[]): string[] {
  const failures: string[] = []
  for (const scheme of schemes) {
    const vars = variables(resolved, scheme)
    const body = color(vars, 'var(--mantine-color-body)')
    const pairs = scheme === 'light' ? [...textPairs, ['active nav link', '--keel-nav-active-color', '--keel-nav-active-bg'] as const] : textPairs
    for (const [label, text, background] of pairs) {
      const bg = color(vars, `var(${background})`, body)
      const ratio = contrastRatio(color(vars, `var(${text})`, bg), bg)
      if (ratio < 4.5) failures.push(`${resolved.spec.id}/${scheme}: ${label} ${ratio.toFixed(2)}:1`)
    }
  }
  return failures
}

const schemesOf = (r: ResolvedKeelTheme): Scheme[] => (r.forceColorScheme ? [r.forceColorScheme] : ['light', 'dark'])

/** Deterministic pseudo-random brand colors (any hue, saturation and lightness a tenant might pick). */
function randomColors(count: number, seed = 42): string[] {
  let state = seed
  const next = () => ((state = (state * 1103515245 + 12345) % 2147483648) / 2147483648)
  return Array.from({ length: count }, () => `#${Math.floor(next() * 0xffffff).toString(16).padStart(6, '0')}`)
}

const edgeColors = ['#000000', '#ffffff', '#ffff00', '#00ff00', '#00ffff', '#0000ff', '#ff0000', '#808080', '#22b8cf', '#0b7285', '#3b5bdb', '#fab005']

describe('theme presets meet WCAG AA', () => {
  it.each(builtInPresets.map((p) => [p.id]))('%s over the app base theme', (id) => {
    const resolved = createKeelTheme(findThemePreset(id)!, { base: appBase })
    expect(contrastFailures(resolved, schemesOf(resolved))).toEqual([])
  })

  it.each(builtInPresets.map((p) => [p.id]))('%s with any tenant primary color', (id) => {
    const failures = [...edgeColors, ...randomColors(150)].flatMap((primaryColor) => {
      const resolved = createKeelTheme(findThemePreset(id)!, { base: appBase, branding: { primaryColor } })
      return contrastFailures(resolved, schemesOf(resolved)).map((f) => `${primaryColor} ${f}`)
    })
    expect(failures).toEqual([])
  })

  it('flags a theme that does not (the check itself works)', () => {
    // Mantine's stock blue-6 under white text is about 3.6:1.
    const stock = createKeelTheme(findThemePreset('default')!, { base: createTheme({}) })
    expect(contrastFailures(stock, ['light'])).toContainEqual(expect.stringMatching(/^default\/light: filled button 3\.\d+:1$/))
  })
})

describe('generated palettes', () => {
  it('hit the shade luminance targets whatever the hue', () => {
    for (const hex of [...edgeColors, ...randomColors(50, 7)]) {
      const palette = generatePalette(hex)
      expect(palette).toHaveLength(10)
      palette.forEach((shade, i) => {
        if (i === 6 && shade === hex) return // an accessible brand color is kept exactly
        // Pure black / white / grays have no hue: lightness still reaches every target.
        expect(Math.abs(relativeLuminance(parseHex(shade)!) - SHADE_LUMINANCE[i]!), `${hex}[${i}]`).toBeLessThan(0.01)
      })
      expect(contrastRatio(palette[GENERATED_PRIMARY_SHADE.light], '#ffffff'), hex).toBeGreaterThanOrEqual(4.5)
      expect(contrastRatio(palette[GENERATED_PRIMARY_SHADE.dark], '#ffffff'), hex).toBeGreaterThanOrEqual(4.5)
    }
  })

  it('keep an accessible brand color exactly as the filled shade', () => {
    expect(generatePalette('#0b7285')[6]).toBe('#0b7285')
    expect(generatePalette('#ffff00')[6]).not.toBe('#ffff00')
    expect(() => generatePalette('red')).toThrow()
  })
})

describe('createKeelTheme', () => {
  it('lets branding override the preset and ignores invalid tokens', () => {
    const compact = findThemePreset('compact')!
    const branded = createKeelTheme(compact, { base: appBase, branding: { primaryColor: '#0b7285', radius: 'xl', font: 'monospace' } }).theme
    expect(branded.primaryColor).toBe(BRAND_COLOR)
    expect(branded.colors?.[BRAND_COLOR]?.[6]).toBe('#0b7285')
    expect(branded.defaultRadius).toBe('xl')
    expect(branded.fontFamily).toBe(KEEL_FONTS.monospace)
    expect(branded.components?.Button?.defaultProps).toEqual({ size: 'xs' })

    const invalid = createKeelTheme(compact, {
      base: appBase,
      branding: { primaryColor: 'url(x)', radius: 'huge' as never, font: 'Comic Sans' as never },
    }).theme
    expect(invalid.primaryColor).toBe('indigo')
    expect(invalid.defaultRadius).toBe('xs')
    expect(invalid.fontFamily).toBeUndefined() // the app's font stays
  })

  it('keeps the app base for the default preset and sets shell geometry variables', () => {
    const resolved = createKeelTheme(findThemePreset('default')!, { base: appBase })
    expect(resolved.theme.primaryColor).toBe('indigo')
    expect(resolved.forceColorScheme).toBeUndefined()
    expect(variables(resolved, 'light')['--keel-header-height']).toBe('48px')
    const touch = createKeelTheme(findThemePreset('touch')!, { base: appBase })
    expect(variables(touch, 'dark')['--keel-nav-item-height']).toBe('48px')
    expect(touch.density).toBe('comfortable')
    expect(createKeelTheme(findThemePreset('industrial-dark')!).forceColorScheme).toBe('dark')
  })
})

describe('preset choice', () => {
  it('prefers the user, then the tenant, then the app default, then default', () => {
    expect(effectivePreset('compact', 'touch', 'industrial-dark').id).toBe('compact')
    expect(effectivePreset(null, 'touch', 'industrial-dark').id).toBe('touch')
    expect(effectivePreset('gone', 'unknown', 'industrial-dark').id).toBe('industrial-dark')
    expect(effectivePreset(null, null, undefined).id).toBe('default')
  })

  it('registers app presets with valid ids only', () => {
    registerThemePreset({ id: 'plant-floor', label: 'Plant floor', primaryColor: '#2b8a3e' })
    expect(themePresets().map((p) => p.id)).toContain('plant-floor')
    expect(effectivePreset(null, 'plant-floor', undefined).id).toBe('plant-floor')
    expect(() => registerThemePreset({ id: 'Bad Id', label: 'x' })).toThrow()
    const extra = [{ id: 'kiosk', label: 'Kiosk' }]
    expect(effectivePreset('kiosk', null, undefined, extra).id).toBe('kiosk')
  })
})

describe('branding validation', () => {
  it('accepts allow-listed tokens and rejects the rest', () => {
    expect(validateBrandingTokens({ appName: 'Acme Ops', primaryColor: '#0B7285', radius: 'md', font: 'inter', theme: 'touch' })).toEqual({})
    expect(validateBrandingTokens(emptyBrandingTokens)).toEqual({})
    expect(
      validateBrandingTokens({ appName: 'x'.repeat(61), primaryColor: 'red; background: url(x)', radius: 'huge' as never, font: 'Papyrus' as never, theme: '../x' }),
    ).toEqual({
      appName: 'branding.error.appName',
      primaryColor: 'branding.error.color',
      radius: 'branding.error.choice',
      font: 'branding.error.choice',
      theme: 'branding.error.choice',
    })
    expect(validateBrandingTokens({ ...emptyBrandingTokens, appName: 'two\nlines' }).appName).toBe('branding.error.appName')
  })
})
