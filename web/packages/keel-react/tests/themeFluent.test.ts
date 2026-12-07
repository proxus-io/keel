import { createTheme, type MantineThemeOverride } from '@mantine/core'
import { describe, expect, it } from 'vitest'
import { contrastRatio, parseHex, relativeLuminance } from '../src/theme/color'
import { BRAND_COLOR, createKeelTheme, fullTheme, keelThemeOverride, specVars } from '../src/theme/createKeelTheme'
import { fluentTier } from '../src/theme/fluent/components'
import { fluentPreset } from '../src/theme/fluent/preset'
import { BRAND_STEPS, brandTokens, brandWeb, fluentBrandRamp, neutralTokens, shadow } from '../src/theme/fluent/tokens'
import { activeBrandRamp } from '../src/theme/fluent/vars'
import { findThemePreset } from '../src/theme/presets'
import { acquirePresetStylesheet, mountedPresetStylesheets, scopedPresetCss } from '../src/theme/presetStyles'
import { KEEL_FONTS, type KeelThemeSpec } from '../src/theme/spec'

const appBase: MantineThemeOverride = createTheme({
  primaryColor: 'indigo',
  primaryShade: { light: 7, dark: 7 },
  defaultRadius: 'sm',
  fontSizes: { xs: '0.75rem', sm: '0.875rem', md: '0.9375rem', lg: '1.0625rem', xl: '1.1875rem' },
  components: { Button: { defaultProps: { size: 'xs' } }, TextInput: { defaultProps: { size: 'sm' } } },
})

describe('Fluent tokens', () => {
  it('keep the documented Fluent values', () => {
    expect(brandWeb[80]).toBe('#0f6cbd')
    expect(neutralTokens.light.colorNeutralForeground1).toBe('#242424')
    expect(neutralTokens.dark.colorNeutralBackground1).toBe('#292929')
    expect(shadow('shadow16', 'light')).toBe('0 0 2px rgba(0,0,0,0.12), 0 8px 16px rgba(0,0,0,0.14)')
    expect(shadow('shadow64', 'dark')).toBe('0 0 8px rgba(0,0,0,0.24), 0 32px 64px rgba(0,0,0,0.28)')
    expect(Object.keys(neutralTokens.dark)).toEqual(Object.keys(neutralTokens.light))
    expect(Object.keys(brandTokens.dark)).toEqual(Object.keys(brandTokens.light))
  })

  it('re-hue the brand ramp for a tenant color at Fluent luminance (exact color kept when accessible)', () => {
    for (const hex of ['#2b8a3e', '#c2255c', '#000000', '#ffff00', '#0b7285']) {
      const ramp = fluentBrandRamp(hex)
      for (const step of BRAND_STEPS) {
        if (step === 80 && ramp[80] === hex) continue
        const delta = Math.abs(relativeLuminance(parseHex(ramp[step])!) - relativeLuminance(parseHex(brandWeb[step])!))
        expect(delta, `${hex}@${step}`).toBeLessThan(0.01)
      }
      // Brand background (light step 80, dark step 70) carries white text.
      expect(contrastRatio(ramp[80], '#ffffff'), hex).toBeGreaterThanOrEqual(4.5)
      expect(contrastRatio(ramp[70], '#ffffff'), hex).toBeGreaterThanOrEqual(4.5)
    }
    expect(fluentBrandRamp('#0b7285')[80]).toBe('#0b7285')
    expect(fluentBrandRamp('#ffff00')[80]).not.toBe('#ffff00')
  })

  it('map Mantine sizes to Fluent control sizes', () => {
    expect(['xs', 'sm', 'md', undefined].map(fluentTier)).toEqual(['medium', 'medium', 'medium', 'medium'])
    expect(['lg', 'xl'].map(fluentTier)).toEqual(['large', 'large'])
    expect(fluentTier('compact-xs')).toBe('small')
    expect(fluentTier(40)).toBeNull()
  })
})

describe('Fluent preset composition', () => {
  it('is a built-in preset with its own type ramp, radii, shadows, palettes and dark palette', () => {
    expect(findThemePreset('fluent')).toBe(fluentPreset)
    const theme = createKeelTheme(fluentPreset, { base: appBase }).theme
    expect(theme.primaryColor).toBe('fluent')
    expect(theme.colors?.fluent?.[6]).toBe('#0f6cbd')
    expect(theme.colors?.dark?.[7]).toBe('#292929')
    expect(theme.fontSizes).toMatchObject({ xs: '12px', sm: '14px', md: '14px', lg: '16px' })
    expect(theme.lineHeights).toMatchObject({ sm: '20px', md: '20px' })
    expect(theme.radius).toMatchObject({ xs: '2px', sm: '4px', md: '6px', lg: '8px' })
    expect(theme.shadows?.lg).toBe('var(--fluent-shadow16)')
    expect(theme.fontFamily).toContain('Segoe UI Variable')
    expect(theme.headings?.sizes?.h3).toEqual({ fontSize: '20px', lineHeight: '28px', fontWeight: '600' })
    // The app base's Button size `xs` is replaced by the preset's default (deep merge keeps the base's other components).
    expect(theme.components?.Button?.defaultProps).toEqual({ size: 'sm' })
    expect(theme.components?.TextInput?.defaultProps).toEqual({ size: 'sm' })
    expect(theme.respectReducedMotion).toBe(true)
  })

  it('normalizes control sizes whatever size a view hard-codes', () => {
    const full = fullTheme(createKeelTheme(fluentPreset, { base: appBase }).theme)
    const buttonVars = full.components.Button!.vars! as (t: typeof full, p: object, c: object) => { root: Record<string, string> }
    for (const size of ['xs', 'sm', 'md']) {
      expect(buttonVars(full, { size }, {}).root).toMatchObject({ '--button-height': 'var(--fluent-controlHeightMedium)', '--button-fz': '14px' })
    }
    expect(buttonVars(full, { size: 'compact-xs' }, {}).root).toMatchObject({ '--button-height': 'var(--fluent-controlHeightSmall)', '--button-fz': '12px' })
    // Colored (status) buttons keep their Mantine palette colors; brand buttons get Fluent's appearance.
    expect(buttonVars(full, { variant: 'filled', color: 'red' }, {}).root['--button-bg']).toBeUndefined()
    expect(buttonVars(full, { variant: 'filled' }, {}).root['--button-bg']).toBe('var(--fluent-colorBrandBackground)')
  })

  it('emits every Fluent token per scheme and maps Mantine variables onto them', () => {
    const resolved = createKeelTheme(fluentPreset, { base: appBase })
    const vars = resolved.cssVariablesResolver(fullTheme(resolved.theme))
    expect(vars.light['--fluent-colorNeutralStroke1']).toBe('#d1d1d1')
    expect(vars.dark['--fluent-colorNeutralStroke1']).toBe('#666666')
    expect(vars.light['--fluent-colorBrandBackground']).toBe('#0f6cbd')
    expect(vars.dark['--fluent-colorBrandBackground']).toBe('#115ea3')
    expect(vars.light['--mantine-color-body']).toBe('var(--fluent-colorNeutralBackground1)')
    expect(vars.variables['--fluent-controlHeightMedium']).toBe('32px')
    expect(vars.variables['--keel-header-height']).toBe('48px')
  })

  it('lets tenant branding recolor the brand ramp, change the radius and the font family (type ramp kept)', () => {
    const branded = createKeelTheme(fluentPreset, { base: appBase, branding: { primaryColor: '#0b7285', radius: 'md', font: 'inter' } })
    const full = fullTheme(branded.theme)
    expect(branded.theme.primaryColor).toBe(BRAND_COLOR)
    expect(branded.theme.defaultRadius).toBe('md')
    expect(branded.theme.fontFamily).toBe(KEEL_FONTS.inter)
    expect(branded.theme.fontSizes?.sm).toBe('14px')
    expect(activeBrandRamp(full)[80]).toBe('#0b7285')
    expect(specVars(fluentPreset, full).light?.['--fluent-colorBrandBackground']).toBe('#0b7285')
    expect(specVars(fluentPreset, full).dark?.['--fluent-colorBrandBackground']).toBe(activeBrandRamp(full)[70])
  })

  it('honors brandable: a preset may refuse tenant tokens', () => {
    const locked: KeelThemeSpec = { id: 'locked', label: 'Locked', primaryColor: 'teal', radius: 'xs', brandable: { primaryColor: false, radius: false, font: false } }
    const o = keelThemeOverride(locked, { primaryColor: '#2b8a3e', radius: 'xl', font: 'monospace' })
    expect(o.primaryColor).toBe('teal')
    expect(o.defaultRadius).toBe('xs')
    expect(o.fontFamily).toBeUndefined()
  })

  it('applies a preset `mantine` override after its tokens and components, branding still last', () => {
    const spec: KeelThemeSpec = { id: 'x', label: 'X', radius: 'xs', components: { Badge: { defaultProps: { size: 'lg' } } }, mantine: { defaultRadius: 'md', components: { Badge: { defaultProps: { radius: 'xl' } } } } }
    const o = keelThemeOverride(spec, { radius: 'lg' })
    expect(o.defaultRadius).toBe('lg')
    expect(o.components?.Badge?.defaultProps).toEqual({ size: 'lg', radius: 'xl' })
  })
})

/** A minimal DOM for the stylesheet registry (tests run in node). */
function fakeDocument() {
  const head: { children: { attrs: Record<string, string>; textContent: string; removed: boolean }[]; appendChild: (e: never) => void } = {
    children: [],
    appendChild(e) {
      this.children.push(e)
    },
  }
  return {
    head,
    createElement: () => {
      const el = { attrs: {} as Record<string, string>, textContent: '', removed: false, setAttribute: (k: string, v: string) => (el.attrs[k] = v), remove: () => (el.removed = true) }
      return el
    },
  } as unknown as Document & { head: typeof head }
}

describe('preset stylesheets', () => {
  it('scope a preset stylesheet to its subtree, excluding nested other presets', () => {
    const css = scopedPresetCss('fluent', ':scope .a { color: red; }')
    expect(css).toContain("@scope ([data-keel-theme='fluent']) to ([data-keel-theme]:not([data-keel-theme='fluent']))")
    expect(css).toContain(':scope .a { color: red; }')
  })

  it('are added once, reference counted, and removed when the last user releases them (preset switch cleanup)', () => {
    const doc = fakeDocument()
    const releaseProvider = acquirePresetStylesheet(fluentPreset, doc)
    const releasePreview = acquirePresetStylesheet(fluentPreset, doc)
    expect(doc.head.children).toHaveLength(1)
    expect(mountedPresetStylesheets()).toContain('fluent')
    releaseProvider()
    releaseProvider() // idempotent
    expect(doc.head.children[0]!.removed).toBe(false)
    releasePreview()
    expect(doc.head.children[0]!.removed).toBe(true)
    expect(mountedPresetStylesheets()).not.toContain('fluent')
    // Presets without a stylesheet add nothing.
    acquirePresetStylesheet(findThemePreset('compact')!, doc)()
    expect(doc.head.children).toHaveLength(1)
  })

  it('cover every Mantine component the preset styles with scoped selectors only', () => {
    const css = fluentPreset.stylesheet!
    for (const part of ['Button-root', 'Input-wrapper', 'Checkbox-input', 'Radio-radio', 'Switch-track', 'SegmentedControl-root', 'Tabs-tab', 'Menu-item', 'Combobox-option', 'Tooltip-tooltip', 'Modal-content', 'Drawer-content', 'Notification-root', 'Alert-root', 'NavLink-root', 'Breadcrumbs-breadcrumb', 'Badge-root', 'Accordion-control', 'Table-th'])
      expect(css, part).toContain(`.mantine-${part}`)
    for (const keel of ['.keel-grid thead th', '.keel-tab[data-active]', '.keel-nav-group']) expect(css).toContain(keel)
    const rules = css.split('\n').filter((l) => /^[.\w[#]/.test(l.trim()) && l.trim().endsWith('{') && !l.trim().startsWith('@'))
    expect(rules.filter((r) => !r.trim().startsWith(':scope'))).toEqual([])
    expect(css).toContain('prefers-reduced-motion: reduce')
  })
})
