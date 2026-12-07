import { ActionIcon, Menu, Text, Tooltip, useMantineColorScheme, type MantineColorScheme } from '@mantine/core'
import { IconCheck, IconDeviceDesktop, IconMoon, IconPalette, IconSun } from '@tabler/icons-react'
import { t } from '../i18n/i18n'
import { useColorSchemeChoice } from '../settings/SettingsSync'
import { useKeelTheme } from './KeelThemeProvider'
import type { KeelThemeSpec } from './spec'

/** The menu label of a preset: the i18n key `theme.preset.<id>` when it exists, else the preset's own label. */
export const presetLabel = (preset: KeelThemeSpec): string => {
  const key = `theme.preset.${preset.id}`
  const text = t(key)
  return text === key ? preset.label : text
}

const schemes: { value: MantineColorScheme; key: string; icon: typeof IconSun }[] = [
  { value: 'light', key: 'theme.schemeLight', icon: IconSun },
  { value: 'dark', key: 'theme.schemeDark', icon: IconMoon },
  { value: 'auto', key: 'theme.schemeAuto', icon: IconDeviceDesktop },
]

/**
 * Header menu of {@link KeelThemeProvider}: theme presets and the color scheme (light / dark / system), saved as the user's settings
 * (`ui.theme`, `ui.colorScheme`; on this device too). Values the organization locked cannot be changed.
 * A preset that forces a scheme disables the scheme items. Renders nothing without a KeelThemeProvider.
 */
export function ThemeMenu() {
  const controller = useKeelTheme()
  const { colorScheme } = useMantineColorScheme()
  const scheme = useColorSchemeChoice()
  if (!controller) return null
  const forced = controller.resolved.forceColorScheme
  const presetLocked = controller.settingsPreset?.locked ?? false
  const label = t('theme.menu')
  const check = (on: boolean) => (on ? <IconCheck size={14} aria-hidden /> : null)
  return (
    <Menu position="bottom-end" withinPortal shadow="md" width={220}>
      <Menu.Target>
        <Tooltip label={label}>
          <ActionIcon variant="default" size="md" aria-label={label} data-testid="keel-theme-menu">
            <IconPalette size={16} />
          </ActionIcon>
        </Tooltip>
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Label>{t('theme.presets')}</Menu.Label>
        {controller.presets.map((preset) => (
          <Menu.Item
            key={preset.id}
            onClick={() => controller.setPreset(preset.id)}
            disabled={presetLocked && controller.presetId !== preset.id}
            rightSection={check(controller.presetId === preset.id)}
            data-testid={`keel-theme-${preset.id}`}
            data-active={controller.presetId === preset.id || undefined}
          >
            {presetLabel(preset)}
          </Menu.Item>
        ))}
        {controller.userPreset && !presetLocked ? (
          <Menu.Item onClick={() => controller.setPreset(null)} data-testid="keel-theme-follow-default">
            <Text fz="sm" c="dimmed">
              {t('theme.followDefault')}
            </Text>
          </Menu.Item>
        ) : null}
        <Menu.Divider />
        <Menu.Label>{forced ? t('theme.schemeForced') : t('theme.scheme')}</Menu.Label>
        {schemes.map((s) => (
          <Menu.Item
            key={s.value}
            disabled={!!forced || scheme.locked}
            leftSection={<s.icon size={14} aria-hidden />}
            rightSection={check(!forced && colorScheme === s.value)}
            onClick={() => scheme.set(s.value)}
            data-testid={`keel-scheme-${s.value}`}
          >
            {t(s.key)}
          </Menu.Item>
        ))}
      </Menu.Dropdown>
    </Menu>
  )
}
