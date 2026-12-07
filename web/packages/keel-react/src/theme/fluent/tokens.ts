/**
 * Microsoft Fluent 2 (Fluent UI web) design tokens, transcribed by hand from `@fluentui/tokens` 1.0.0-alpha.25 (MIT, published
 * 2026-11-24): `webLightTheme`, `webDarkTheme`, `brandWeb` and the shared color ramps (fluent2.microsoft.design). The package is not
 * a dependency; only the values Keel's Fluent preset uses are copied. Keys keep Fluent's token names so they can be checked against
 * the source one by one.
 */
import { contrastRatio, parseHex, rampWithLuminance, relativeLuminance } from '../color'

export const FLUENT_TOKENS_SOURCE = '@fluentui/tokens@1.0.0-alpha.25 (webLightTheme / webDarkTheme)'

/** `brandWeb`: the 16-step brand ramp of Fluent web (step 80 = #0F6CBD is the brand color). */
export const brandWeb = {
  10: '#061724',
  20: '#082338',
  30: '#0a2e4a',
  40: '#0c3b5e',
  50: '#0e4775',
  60: '#0f548c',
  70: '#115ea3',
  80: '#0f6cbd',
  90: '#2886de',
  100: '#479ef5',
  110: '#62abf5',
  120: '#77b7f7',
  130: '#96c6fa',
  140: '#b4d6fa',
  150: '#cfe4fa',
  160: '#ebf3fc',
} as const

export type BrandStep = keyof typeof brandWeb
export const BRAND_STEPS = Object.keys(brandWeb).map(Number) as BrandStep[]
export type BrandRamp = Record<BrandStep, string>

/**
 * The brand ramp of a tenant color: Fluent's 16 steps re-hued to the tenant's hue and saturation at the same relative luminance, so
 * every brand token keeps Fluent's contrast. An accessible tenant color (white text ≥ 4.5:1) within steps 70–90 is used exactly as step 80.
 */
export function fluentBrandRamp(hex: string): BrandRamp {
  const targets = BRAND_STEPS.map((s) => relativeLuminance(parseHex(brandWeb[s])!))
  const colors = rampWithLuminance(hex, targets)
  const ramp = Object.fromEntries(BRAND_STEPS.map((s, i) => [s, colors[i]!])) as BrandRamp
  const y = relativeLuminance(parseHex(hex)!)
  if (contrastRatio(hex, '#ffffff') >= 4.5 && y <= targets[BRAND_STEPS.indexOf(90)]! && y >= targets[BRAND_STEPS.indexOf(70)]!) ramp[80] = hex.toLowerCase()
  return ramp
}

/** Brand tokens as steps of the brand ramp (webLightTheme / webDarkTheme), so a tenant color recolors all of them. */
export const brandTokens = {
  light: {
    colorBrandBackground: 80,
    colorBrandBackgroundHover: 70,
    colorBrandBackgroundPressed: 40,
    colorBrandBackgroundSelected: 60,
    colorCompoundBrandBackground: 80,
    colorCompoundBrandBackgroundHover: 70,
    colorCompoundBrandBackgroundPressed: 60,
    colorCompoundBrandForeground1: 80,
    colorCompoundBrandStroke: 80,
    colorBrandForeground1: 80,
    colorBrandForeground2: 70,
    colorBrandForeground2Hover: 60,
    colorBrandForegroundLink: 70,
    colorBrandForegroundLinkHover: 60,
    colorBrandForegroundLinkPressed: 40,
    colorBrandBackground2: 160,
    colorBrandBackground2Hover: 150,
    colorBrandBackground2Pressed: 130,
    colorBrandStroke1: 80,
    colorBrandStroke2: 140,
    colorBrandStroke2Hover: 120,
    colorNeutralStrokeAccessibleSelected: 80,
    colorNeutralForeground2BrandHover: 80,
    colorNeutralForeground2BrandSelected: 80,
  },
  dark: {
    colorBrandBackground: 70,
    colorBrandBackgroundHover: 80,
    colorBrandBackgroundPressed: 40,
    colorBrandBackgroundSelected: 60,
    colorCompoundBrandBackground: 100,
    colorCompoundBrandBackgroundHover: 110,
    colorCompoundBrandBackgroundPressed: 90,
    colorCompoundBrandForeground1: 100,
    colorCompoundBrandStroke: 100,
    colorBrandForeground1: 100,
    colorBrandForeground2: 110,
    colorBrandForeground2Hover: 130,
    colorBrandForegroundLink: 100,
    colorBrandForegroundLinkHover: 110,
    colorBrandForegroundLinkPressed: 90,
    colorBrandBackground2: 20,
    colorBrandBackground2Hover: 40,
    colorBrandBackground2Pressed: 10,
    colorBrandStroke1: 100,
    colorBrandStroke2: 50,
    colorBrandStroke2Hover: 50,
    colorNeutralStrokeAccessibleSelected: 100,
    colorNeutralForeground2BrandHover: 100,
    colorNeutralForeground2BrandSelected: 100,
  },
} as const satisfies Record<'light' | 'dark', Record<string, BrandStep>>

export type BrandTokenName = keyof (typeof brandTokens)['light']

/** Neutral, status and shadow-color tokens of webLightTheme and webDarkTheme (same keys in both). */
export const neutralTokens = {
  light: {
    colorNeutralForeground1: '#242424',
    colorNeutralForeground2: '#424242',
    colorNeutralForeground2Hover: '#242424',
    colorNeutralForeground2Pressed: '#242424',
    colorNeutralForeground3: '#616161',
    colorNeutralForeground3Hover: '#424242',
    colorNeutralForeground4: '#707070',
    colorNeutralForegroundDisabled: '#bdbdbd',
    colorNeutralForegroundOnBrand: '#ffffff',
    colorNeutralForegroundInverted: '#ffffff',
    colorNeutralForegroundStaticInverted: '#ffffff',
    colorNeutralBackground1: '#ffffff',
    colorNeutralBackground1Hover: '#f5f5f5',
    colorNeutralBackground1Pressed: '#e0e0e0',
    colorNeutralBackground1Selected: '#ebebeb',
    colorNeutralBackground2: '#fafafa',
    colorNeutralBackground2Hover: '#f0f0f0',
    colorNeutralBackground3: '#f5f5f5',
    colorNeutralBackground3Hover: '#ebebeb',
    colorNeutralBackground3Selected: '#e0e0e0',
    colorNeutralBackground4: '#f0f0f0',
    colorNeutralBackground4Hover: '#fafafa',
    colorNeutralBackground4Pressed: '#f5f5f5',
    colorNeutralBackground4Selected: '#ffffff',
    colorNeutralBackground5: '#ebebeb',
    colorNeutralBackground6: '#e6e6e6',
    colorNeutralBackgroundStatic: '#333333',
    colorNeutralBackgroundInverted: '#292929',
    colorNeutralBackgroundDisabled: '#f0f0f0',
    colorSubtleBackgroundHover: '#f5f5f5',
    colorSubtleBackgroundPressed: '#e0e0e0',
    colorSubtleBackgroundSelected: '#ebebeb',
    colorNeutralStrokeAccessible: '#616161',
    colorNeutralStrokeAccessibleHover: '#575757',
    colorNeutralStrokeAccessiblePressed: '#4d4d4d',
    colorNeutralStroke1: '#d1d1d1',
    colorNeutralStroke1Hover: '#c7c7c7',
    colorNeutralStroke1Pressed: '#b3b3b3',
    colorNeutralStroke1Selected: '#bdbdbd',
    colorNeutralStroke2: '#e0e0e0',
    colorNeutralStroke3: '#f0f0f0',
    colorNeutralStrokeDisabled: '#e0e0e0',
    colorStrokeFocus1: '#ffffff',
    colorStrokeFocus2: '#000000',
    colorBackgroundOverlay: 'rgba(0, 0, 0, 0.4)',
    colorNeutralShadowAmbient: 'rgba(0,0,0,0.12)',
    colorNeutralShadowKey: 'rgba(0,0,0,0.14)',
    colorStatusSuccessBackground1: '#f1faf1',
    colorStatusSuccessForeground1: '#0e700e',
    colorStatusSuccessForeground3: '#107c10',
    colorStatusSuccessBorder1: '#9fd89f',
    colorStatusWarningBackground1: '#fff9f5',
    colorStatusWarningForeground1: '#bc4b09',
    colorStatusWarningForeground3: '#bc4b09',
    colorStatusWarningBorder1: '#fdcfb4',
    colorStatusDangerBackground1: '#fdf3f4',
    colorStatusDangerForeground1: '#b10e1c',
    colorStatusDangerForeground3: '#c50f1f',
    colorStatusDangerBorder1: '#eeacb2',
    colorPaletteRedBorder2: '#d13438',
    colorPaletteRedForeground1: '#bc2f32',
    colorPaletteRedForeground3: '#d13438',
  },
  dark: {
    colorNeutralForeground1: '#ffffff',
    colorNeutralForeground2: '#d6d6d6',
    colorNeutralForeground2Hover: '#ffffff',
    colorNeutralForeground2Pressed: '#ffffff',
    colorNeutralForeground3: '#adadad',
    colorNeutralForeground3Hover: '#d6d6d6',
    colorNeutralForeground4: '#999999',
    colorNeutralForegroundDisabled: '#5c5c5c',
    colorNeutralForegroundOnBrand: '#ffffff',
    colorNeutralForegroundInverted: '#242424',
    colorNeutralForegroundStaticInverted: '#ffffff',
    colorNeutralBackground1: '#292929',
    colorNeutralBackground1Hover: '#3d3d3d',
    colorNeutralBackground1Pressed: '#1f1f1f',
    colorNeutralBackground1Selected: '#383838',
    colorNeutralBackground2: '#1f1f1f',
    colorNeutralBackground2Hover: '#333333',
    colorNeutralBackground3: '#141414',
    colorNeutralBackground3Hover: '#292929',
    colorNeutralBackground3Selected: '#242424',
    colorNeutralBackground4: '#0a0a0a',
    colorNeutralBackground4Hover: '#1f1f1f',
    colorNeutralBackground4Pressed: '#000000',
    colorNeutralBackground4Selected: '#1a1a1a',
    colorNeutralBackground5: '#000000',
    colorNeutralBackground6: '#333333',
    colorNeutralBackgroundStatic: '#3d3d3d',
    colorNeutralBackgroundInverted: '#ffffff',
    colorNeutralBackgroundDisabled: '#141414',
    colorSubtleBackgroundHover: '#383838',
    colorSubtleBackgroundPressed: '#2e2e2e',
    colorSubtleBackgroundSelected: '#333333',
    colorNeutralStrokeAccessible: '#adadad',
    colorNeutralStrokeAccessibleHover: '#bdbdbd',
    colorNeutralStrokeAccessiblePressed: '#b3b3b3',
    colorNeutralStroke1: '#666666',
    colorNeutralStroke1Hover: '#757575',
    colorNeutralStroke1Pressed: '#6b6b6b',
    colorNeutralStroke1Selected: '#707070',
    colorNeutralStroke2: '#525252',
    colorNeutralStroke3: '#3d3d3d',
    colorNeutralStrokeDisabled: '#424242',
    colorStrokeFocus1: '#000000',
    colorStrokeFocus2: '#ffffff',
    colorBackgroundOverlay: 'rgba(0, 0, 0, 0.5)',
    colorNeutralShadowAmbient: 'rgba(0,0,0,0.24)',
    colorNeutralShadowKey: 'rgba(0,0,0,0.28)',
    colorStatusSuccessBackground1: '#052505',
    colorStatusSuccessForeground1: '#54b054',
    colorStatusSuccessForeground3: '#9fd89f',
    colorStatusSuccessBorder1: '#107c10',
    colorStatusWarningBackground1: '#4a1e04',
    colorStatusWarningForeground1: '#faa06b',
    colorStatusWarningForeground3: '#f98845',
    colorStatusWarningBorder1: '#f7630c',
    colorStatusDangerBackground1: '#3b0509',
    colorStatusDangerForeground1: '#dc626d',
    colorStatusDangerForeground3: '#eeacb2',
    colorStatusDangerBorder1: '#c50f1f',
    colorPaletteRedBorder2: '#e37d80',
    colorPaletteRedForeground1: '#e37d80',
    colorPaletteRedForeground3: '#e37d80',
  },
} as const

export type NeutralTokenName = keyof (typeof neutralTokens)['light']
export type FluentColorToken = BrandTokenName | NeutralTokenName

/** Elevation (`shadow2` … `shadow64`): ambient + key shadow, built from the scheme's shadow colors. */
export const shadowSteps = { shadow2: [2, 1, 2], shadow4: [2, 2, 4], shadow8: [2, 4, 8], shadow16: [2, 8, 16], shadow28: [8, 14, 28], shadow64: [8, 32, 64] } as const
export type ShadowToken = keyof typeof shadowSteps
export const shadow = (token: ShadowToken, scheme: 'light' | 'dark'): string => {
  const [ambient, y, blur] = shadowSteps[token]
  const t = neutralTokens[scheme]
  return `0 0 ${ambient}px ${t.colorNeutralShadowAmbient}, 0 ${y}px ${blur}px ${t.colorNeutralShadowKey}`
}

export const borderRadius = { none: '0', small: '2px', medium: '4px', large: '6px', xLarge: '8px', x2Large: '12px', circular: '10000px' } as const
export const strokeWidth = { thin: '1px', thick: '2px', thicker: '3px', thickest: '4px' } as const
export const spacing = { none: '0', xxs: '2px', xs: '4px', sNudge: '6px', s: '8px', mNudge: '10px', m: '12px', l: '16px', xl: '20px', xxl: '24px', xxxl: '32px' } as const
export const fontSize = { base100: '10px', base200: '12px', base300: '14px', base400: '16px', base500: '20px', base600: '24px', hero700: '28px', hero800: '32px', hero900: '40px', hero1000: '68px' } as const
export const lineHeight = { base100: '14px', base200: '16px', base300: '20px', base400: '22px', base500: '28px', base600: '32px', hero700: '36px', hero800: '40px', hero900: '52px', hero1000: '92px' } as const
export const fontWeight = { regular: 400, medium: 500, semibold: 600, bold: 700 } as const
export const duration = { ultraFast: '50ms', faster: '100ms', fast: '150ms', normal: '200ms', gentle: '250ms', slow: '300ms', slower: '400ms', ultraSlow: '500ms' } as const
export const curve = {
  accelerateMid: 'cubic-bezier(1,0,1,1)',
  decelerateMid: 'cubic-bezier(0,0,0,1)',
  decelerateMax: 'cubic-bezier(0.1,0.9,0.2,1)',
  easyEase: 'cubic-bezier(0.33,0,0.67,1)',
  easyEaseMax: 'cubic-bezier(0.8,0,0.2,1)',
} as const

/**
 * Font stack of the preset. Segoe UI Variable / Segoe UI are Windows system fonts (not redistributable, so none is bundled); other
 * platforms fall back to their system UI font. Fluent's own `fontFamilyBase` lists the same families after Segoe.
 */
export const fontFamilyBase = '"Segoe UI Variable", "Segoe UI", -apple-system, BlinkMacSystemFont, Roboto, "Helvetica Neue", sans-serif'
export const fontFamilyMonospace = 'Consolas, "Courier New", Courier, monospace'

/** The Fluent 2 type ramp (size / line height / weight). */
export const typeRamp = {
  caption2: [fontSize.base100, lineHeight.base100, fontWeight.regular],
  caption1: [fontSize.base200, lineHeight.base200, fontWeight.regular],
  caption1Strong: [fontSize.base200, lineHeight.base200, fontWeight.semibold],
  body1: [fontSize.base300, lineHeight.base300, fontWeight.regular],
  body1Strong: [fontSize.base300, lineHeight.base300, fontWeight.semibold],
  subtitle2: [fontSize.base400, lineHeight.base400, fontWeight.semibold],
  subtitle1: [fontSize.base500, lineHeight.base500, fontWeight.semibold],
  title3: [fontSize.base600, lineHeight.base600, fontWeight.semibold],
  title2: [fontSize.hero700, lineHeight.hero700, fontWeight.semibold],
  title1: [fontSize.hero800, lineHeight.hero800, fontWeight.semibold],
  largeTitle: [fontSize.hero900, lineHeight.hero900, fontWeight.semibold],
} as const

/** Control heights of Fluent's small / medium / large sizes (buttons, inputs, dropdowns). */
export const controlHeight = { small: '24px', medium: '32px', large: '40px' } as const

/**
 * Status and accent ramps (`cranberry` = danger, `green` = success, `darkOrange` / `marigold` = warning, `blue`, `teal`, `grape`) as
 * 10-shade Mantine palettes: tint60 … tint20, primary, shade10 … shade40 (shade 6 = shade10 carries white text).
 */
const ramp = (r: readonly [string, string, string, string, string, string, string, string, string, string]) => r
export const statusPalettes = {
  red: ramp(['#fdf3f4', '#f6d1d5', '#eeacb2', '#dc626d', '#d33f4c', '#c50f1f', '#b10e1c', '#960b18', '#6e0811', '#3b0509']),
  green: ramp(['#f1faf1', '#c9eac9', '#9fd89f', '#54b054', '#359b35', '#107c10', '#0e700e', '#0c5e0c', '#094509', '#052505']),
  orange: ramp(['#fdf6f3', '#f9dcd1', '#f4bfab', '#e9835e', '#e36537', '#da3b01', '#c43501', '#a62d01', '#7a2101', '#411200']),
  yellow: ramp(['#fefbf4', '#fcefd3', '#f9e2ae', '#f2c661', '#efb839', '#eaa300', '#d39300', '#b27c00', '#835b00', '#463100']),
  blue: ramp(['#f3f9fd', '#d0e7f8', '#a9d3f2', '#5caae5', '#3595de', '#0078d4', '#006cbf', '#005ba1', '#004377', '#002440']),
  teal: ramp(['#f0fafa', '#c7ebec', '#9bd9db', '#4cb4b7', '#2aa0a4', '#038387', '#037679', '#026467', '#02494c', '#012728']),
  grape: ramp(['#faf2fb', '#eaceef', '#d9a7e0', '#b55fc1', '#a33fb1', '#881798', '#7a1589', '#671174', '#4c0d55', '#29072e']),
  gray: ramp(['#fafafa', '#f5f5f5', '#ebebeb', '#e0e0e0', '#d1d1d1', '#bdbdbd', '#707070', '#616161', '#424242', '#242424']),
} as const

/** The brand ramp as a Mantine palette (shade 6 = step 80 filled in light, shade 7 = step 70 filled in dark). */
export const brandPalette = [brandWeb[160], brandWeb[150], brandWeb[140], brandWeb[120], brandWeb[100], brandWeb[90], brandWeb[80], brandWeb[70], brandWeb[60], brandWeb[40]] as const

/** Mantine's `dark` palette from the dark neutrals (0 = text … 7 = body). */
export const darkPalette = ['#ffffff', '#d6d6d6', '#adadad', '#999999', '#666666', '#3d3d3d', '#333333', '#292929', '#1f1f1f', '#141414'] as const
