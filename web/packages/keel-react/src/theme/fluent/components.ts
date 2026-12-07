import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Checkbox,
  Combobox,
  Input,
  InputWrapper,
  Loader,
  Menu,
  Modal,
  Drawer,
  Popover,
  Radio,
  SegmentedControl,
  Switch,
  Tooltip,
  type MantineThemeComponents,
  type MantineTheme,
} from '@mantine/core'
import { fv } from './vars'
import { fontSize } from './tokens'

/**
 * Fluent's control sizes for Mantine's size props: xs / sm / md → medium (32 px, Body1 14/20), lg / xl → large (40 px, 16/22),
 * `compact-*` → small (24 px, Caption1 12/16). Hard-coded `size="xs"` in views therefore renders at Fluent's medium size under this
 * preset (and unchanged under the others): one control height and one font size everywhere.
 */
export type FluentTier = 'small' | 'medium' | 'large'
export function fluentTier(size: unknown): FluentTier | null {
  if (size === undefined || size === 'xs' || size === 'sm' || size === 'md') return 'medium'
  if (size === 'lg' || size === 'xl') return 'large'
  if (typeof size === 'string' && size.startsWith('compact-')) return 'small'
  return null
}

const tierFont = { small: fontSize.base200, medium: fontSize.base300, large: fontSize.base400 } as const
const tierHeight = { small: fv('controlHeightSmall'), medium: fv('controlHeightMedium'), large: fv('controlHeightLarge') } as const
const tierPadding = { small: '8px', medium: '12px', large: '16px' } as const

/** Is the component colored with the primary (brand) color, i.e. styled by Fluent's appearances rather than a status palette? */
const isBrand = (theme: MantineTheme, color: unknown) => color === undefined || color === theme.primaryColor

type Appearance = { bg: string; hover: string; pressed: string; color: string; hoverColor: string; bd: string; hoverBd?: string; pressedBd?: string }
const transparentBorder = `1px solid transparent`
/** Fluent button appearances for Mantine's variants: filled = primary, default = secondary, subtle, transparent, outline, light = tint. */
const stroke = (token: string) => `1px solid ${fv(token)}`
const appearances: Record<string, Appearance> = {
  filled: { bg: fv('colorBrandBackground'), hover: fv('colorBrandBackgroundHover'), pressed: fv('colorBrandBackgroundPressed'), color: fv('colorNeutralForegroundOnBrand'), hoverColor: fv('colorNeutralForegroundOnBrand'), bd: transparentBorder },
  default: {
    bg: fv('colorNeutralBackground1'),
    hover: fv('colorNeutralBackground1Hover'),
    pressed: fv('colorNeutralBackground1Pressed'),
    color: fv('colorNeutralForeground1'),
    hoverColor: fv('colorNeutralForeground1'),
    bd: stroke('colorNeutralStroke1'),
    hoverBd: stroke('colorNeutralStroke1Hover'),
    pressedBd: stroke('colorNeutralStroke1Pressed'),
  },
  light: { bg: fv('colorBrandBackground2'), hover: fv('colorBrandBackground2Hover'), pressed: fv('colorBrandBackground2Pressed'), color: fv('colorBrandForeground2'), hoverColor: fv('colorBrandForeground2Hover'), bd: transparentBorder },
  subtle: { bg: 'transparent', hover: fv('colorSubtleBackgroundHover'), pressed: fv('colorSubtleBackgroundPressed'), color: fv('colorNeutralForeground2'), hoverColor: fv('colorNeutralForeground2Hover'), bd: transparentBorder },
  transparent: { bg: 'transparent', hover: 'transparent', pressed: 'transparent', color: fv('colorNeutralForeground2'), hoverColor: fv('colorNeutralForeground2BrandHover'), bd: transparentBorder },
  outline: {
    bg: 'transparent',
    hover: 'transparent',
    pressed: 'transparent',
    color: fv('colorNeutralForeground1'),
    hoverColor: fv('colorNeutralForeground1'),
    bd: stroke('colorNeutralStroke1'),
    hoverBd: stroke('colorNeutralStroke1Hover'),
    pressedBd: stroke('colorNeutralStroke1Pressed'),
  },
}

const appearance = (theme: MantineTheme, variant: unknown, color: unknown, prefix: 'button' | 'ai'): Record<string, string> => {
  const a = isBrand(theme, color) || variant === 'default' || variant === 'subtle' ? appearances[String(variant ?? 'filled')] : undefined
  if (!a) return {}
  return {
    [`--${prefix}-bg`]: a.bg,
    [`--${prefix}-hover`]: a.hover,
    [`--${prefix}-color`]: a.color,
    [`--${prefix}-hover-color`]: a.hoverColor,
    [`--${prefix}-bd`]: a.bd,
    '--fluent-pressed-bg': a.pressed,
    '--fluent-hover-bd': a.hoverBd ?? a.bd,
    '--fluent-pressed-bd': a.pressedBd ?? a.bd,
  }
}

const iconSize = (size: unknown) => (size === 'lg' || size === 'xl' ? tierHeight.large : size === 'md' || size === undefined ? tierHeight.medium : tierHeight.small)

const inputVars = (size: unknown) => {
  const tier = fluentTier(size)
  if (!tier) return {}
  return { '--input-height': tierHeight[tier], '--input-fz': tierFont[tier], '--input-padding-y': tier === 'large' ? '9px' : tier === 'small' ? '3px' : '5px' }
}

/** Mantine component overrides of the Fluent preset: default props and size / appearance variables (state styling is in the stylesheet). */
export const fluentComponents: MantineThemeComponents = {
  Button: Button.extend({
    defaultProps: { size: 'sm' },
    vars: (theme, props) => {
      const tier = fluentTier(props.size)
      const size = tier ? { '--button-height': tierHeight[tier], '--button-fz': tierFont[tier], '--button-padding-x': tierPadding[tier] } : {}
      return { root: { ...size, ...appearance(theme, props.variant, props.color, 'button') } }
    },
  }),
  ActionIcon: ActionIcon.extend({
    defaultProps: { variant: 'subtle' },
    vars: (theme, props) => ({ root: { '--ai-size': iconSize(props.size), ...appearance(theme, props.variant, props.color, 'ai') } }),
  }),
  Input: Input.extend({ vars: (_theme, props) => ({ wrapper: inputVars(props.size) }) }),
  InputWrapper: InputWrapper.extend({
    vars: () => ({
      label: { '--input-label-size': fontSize.base300, '--input-asterisk-color': fv('colorPaletteRedForeground3') },
      description: { '--input-description-size': fontSize.base200 },
      error: { '--input-error-size': fontSize.base200 },
      success: { '--input-success-size': fontSize.base200 },
    }),
  }),
  Combobox: Combobox.extend({
    defaultProps: { shadow: 'lg' },
    vars: () => ({ dropdown: { '--combobox-option-fz': fontSize.base300, '--combobox-option-padding': '6px 8px', '--combobox-padding': '4px' }, options: {} }),
  }),
  SegmentedControl: SegmentedControl.extend({
    vars: (_theme, props) => {
      const tier = fluentTier(props.size) ?? 'medium'
      return { root: { '--sc-font-size': tierFont[tier], '--sc-padding': tier === 'large' ? '8px 16px' : tier === 'small' ? '1px 8px' : '3px 12px', '--sc-color': fv('colorNeutralBackground1') } }
    },
  }),
  Badge: Badge.extend({
    vars: (theme, props) => {
      const large = props.size === 'lg' || props.size === 'xl'
      const tint = isBrand(theme, props.color) && (props.variant === 'light' || props.variant === undefined)
      return {
        root: {
          '--badge-height': large ? '24px' : '20px',
          '--badge-fz': fontSize.base200,
          '--badge-padding-x': large ? '8px' : '6px',
          '--badge-radius': fv('borderRadiusCircular'),
          ...(tint ? { '--badge-bg': fv('colorBrandBackground2'), '--badge-color': fv('colorBrandForeground2'), '--badge-bd': `1px solid ${fv('colorBrandStroke2')}` } : {}),
        },
      }
    },
  }),
  Checkbox: Checkbox.extend({
    vars: (theme, props) => ({
      root: {
        '--checkbox-size': '16px',
        '--checkbox-radius': fv('borderRadiusSmall'),
        ...(isBrand(theme, props.color) ? { '--checkbox-color': fv('colorCompoundBrandBackground') } : {}),
      },
    }),
  }),
  Radio: Radio.extend({ vars: () => ({ root: { '--radio-size': '16px', '--radio-icon-size': '10px', '--radio-color': fv('colorCompoundBrandForeground1') } }) }),
  Switch: Switch.extend({
    vars: () => ({
      root: {
        '--switch-width': '40px',
        '--switch-height': '20px',
        '--switch-thumb-size': '14px',
        '--switch-track-label-padding': '2px',
        '--switch-radius': fv('borderRadiusCircular'),
        '--switch-color': fv('colorCompoundBrandBackground'),
      },
    }),
  }),
  Loader: Loader.extend({ defaultProps: { type: 'oval' } }),
  Tooltip: Tooltip.extend({
    defaultProps: { withArrow: true, arrowSize: 8, openDelay: 250 },
    vars: () => ({ tooltip: { '--tooltip-bg': fv('colorNeutralBackground1'), '--tooltip-color': fv('colorNeutralForeground1'), '--tooltip-radius': fv('borderRadiusMedium') } }),
  }),
  Menu: Menu.extend({ defaultProps: { shadow: 'lg', radius: 'sm' } }),
  Popover: Popover.extend({ defaultProps: { shadow: 'lg', radius: 'sm' } }),
  Modal: Modal.extend({ defaultProps: { radius: 'lg', shadow: 'xl', padding: 'xl', overlayProps: { backgroundOpacity: 1, color: 'var(--fluent-colorBackgroundOverlay)' } } }),
  Drawer: Drawer.extend({ defaultProps: { shadow: 'xl', padding: 'xl', overlayProps: { backgroundOpacity: 1, color: 'var(--fluent-colorBackgroundOverlay)' } } }),
  Alert: Alert.extend({
    defaultProps: { variant: 'light', radius: 'sm' },
    vars: (_theme, props) => {
      const intent = props.color === 'red' ? 'Danger' : props.color === 'green' || props.color === 'teal' ? 'Success' : props.color === 'yellow' || props.color === 'orange' ? 'Warning' : null
      return {
        root: {
          '--alert-bg': intent ? fv(`colorStatus${intent}Background1`) : fv('colorNeutralBackground3'),
          '--alert-bd': `1px solid ${intent ? fv(`colorStatus${intent}Border1`) : fv('colorNeutralStroke2')}`,
          '--alert-color': intent ? fv(`colorStatus${intent}Foreground3`) : fv('colorBrandForeground1'),
          '--alert-radius': fv('borderRadiusMedium'),
        },
      }
    },
  }),
}
