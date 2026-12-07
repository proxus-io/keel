import {
  Anchor,
  Badge,
  Box,
  Button,
  Group,
  MantineThemeProvider,
  Paper,
  Stack,
  Text,
  TextInput,
  Title,
  defaultCssVariablesResolver,
  useComputedColorScheme,
} from '@mantine/core'
import type { CSSProperties, ReactNode } from 'react'
import { t } from '../i18n/i18n'
import { createKeelTheme, fullTheme } from './createKeelTheme'
import { useKeelTheme } from './KeelThemeProvider'
import { findThemePreset } from './presets'
import { THEME_ATTRIBUTE, usePresetStylesheet } from './presetStyles'
import type { KeelBrandingTokens } from './spec'

/**
 * CSS variables of a composed theme for one color scheme, as an inline style: set on a container they scope the theme to its subtree
 * (Mantine components read colors, radius and fonts from these variables).
 */
export const scopedThemeVariables = (resolved: ReturnType<typeof createKeelTheme>, scheme: 'light' | 'dark'): CSSProperties => {
  const theme = fullTheme(resolved.theme)
  const base = defaultCssVariablesResolver(theme)
  const extra = resolved.cssVariablesResolver(theme)
  const vars: Record<string, string> = { ...base.variables, ...base[scheme], ...extra.variables, ...extra[scheme] }
  return vars as CSSProperties
}

export interface ThemePreviewProps {
  /** Preset to preview (default: the active one). */
  presetId?: string
  /** Branding tokens to preview on top of the preset (e.g. the unsaved form values). */
  tokens?: KeelBrandingTokens | null
  /** Shown above the sample controls (e.g. the logo and app name being edited). */
  header?: ReactNode
}

/**
 * A live sample of a theme (preset + branding tokens) next to the real UI: headings, text, a link, buttons, an input and a badge, rendered
 * with the composed theme scoped to the preview box. A preset that forces a color scheme is previewed in that scheme.
 */
export function ThemePreview({ presetId, tokens, header }: ThemePreviewProps) {
  const controller = useKeelTheme()
  const computed = useComputedColorScheme('light', { getInitialValueInEffect: false })
  const spec = findThemePreset(presetId ?? controller?.presetId, controller?.presets) ?? findThemePreset('default')!
  const resolved = createKeelTheme(spec, { base: controller?.base, branding: tokens ?? null })
  const scheme = resolved.forceColorScheme ?? computed
  const style = scopedThemeVariables(resolved, scheme)
  usePresetStylesheet(spec)
  return (
    <MantineThemeProvider theme={resolved.theme} inherit={false}>
      <Paper
        withBorder
        p="md"
        style={{ ...style, background: 'var(--mantine-color-body)', color: 'var(--mantine-color-text)', fontFamily: 'var(--mantine-font-family)' }}
        data-mantine-color-scheme={scheme}
        {...{ [THEME_ATTRIBUTE]: spec.id }}
        data-testid="keel-theme-preview"
        aria-label={t('branding.preview')}
        role="region"
      >
        <Stack gap="sm">
          {header}
          <Title order={4}>{t('branding.previewTitle')}</Title>
          <Text fz="sm">
            {t('branding.previewText')} <Anchor href="#preview" onClick={(e) => e.preventDefault()}>{t('branding.previewLink')}</Anchor>
          </Text>
          <Text fz="sm" c="dimmed">
            {t('branding.previewDimmed')}
          </Text>
          <TextInput label={t('branding.previewInput')} placeholder="ABC-123" readOnly />
          <Group gap="xs">
            <Button>{t('branding.previewPrimary')}</Button>
            <Button variant="light">{t('branding.previewSecondary')}</Button>
            <Button variant="default">{t('common.cancel')}</Button>
            <Badge>{spec.id}</Badge>
          </Group>
          <Box h={4} bg="var(--mantine-primary-color-filled)" style={{ borderRadius: 'var(--mantine-radius-default)' }} />
        </Stack>
      </Paper>
    </MantineThemeProvider>
  )
}
