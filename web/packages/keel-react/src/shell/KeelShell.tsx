import {
  ActionIcon,
  AppShell,
  Burger,
  Group,
  Loader,
  NavLink,
  ScrollArea,
  Stack,
  Text,
  Tooltip,
  useComputedColorScheme,
} from '@mantine/core'
import { useDisclosure } from '@mantine/hooks'
import { IconActivity, IconBrush, IconMoon, IconSettings, IconShieldLock, IconSun, IconTable } from '@tabler/icons-react'
import { AccountButton, UsersNavigation } from '../users/UsersNav'
import { Link, useLocation } from '@tanstack/react-router'
import type { ReactNode } from 'react'
import { useMeta } from '../api/hooks'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { Slot } from '../views/common/Slot'
import { LiveIndicator } from '../live/LiveIndicator'
import { LocaleMenu } from './LocaleMenu'
import { ViewAsBanner } from './ViewAsBanner'
import { ZoneHint } from './ZoneHint'
import { paths } from './paths'
import { t } from '../i18n/i18n'
import { KeelBrand } from '../branding/BrandingSync'
import { useKeel } from '../context'
import { useKeelTheme } from '../theme/KeelThemeProvider'
import { ThemeMenu } from '../theme/ThemeMenu'
import { useColorSchemeChoice } from '../settings/SettingsSync'
import { KeelViewArea } from './views/ViewArea'
import { CommandPalette, CommandPaletteButton } from './palette/CommandPalette'
import { AppActionsMenu } from './appActions/AppActionsMenu'
import { DashboardNavigation } from '../views/dashboard/DashboardNavigation'
import { RuntimeDashboardsNavigation } from '../dashboards/builder/RuntimeDashboardsNavigation'
import { AlarmBell } from '../alarms/AlarmBell'
import { NotificationBell } from '../schedules/NotificationBell'
import { ScheduleDialogHost } from '../schedules/ScheduleDialog'
import { SchedulesNavigation } from '../schedules/SchedulesNavigation'
import { AlarmToasts } from '../alarms/AlarmToasts'

export interface KeelShellProps {
  /** The app's brand (logo / name); the tenant's branding (logo, app name) replaces it when set. */
  brand?: ReactNode
  /** Right side of the header (e.g. the signed-in user menu). */
  headerRight?: ReactNode
  /** The command palette (Ctrl/Cmd+K and a header button); false for apps that bring their own. Default true. */
  palette?: boolean
  children: ReactNode
}

export function ColorSchemeToggle() {
  const scheme = useColorSchemeChoice()
  const computed = useComputedColorScheme('light', { getInitialValueInEffect: true })
  const next = computed === 'dark' ? 'light' : 'dark'
  const label = next === 'dark' ? t('shell.themeDark') : t('shell.themeLight')
  return (
    <Tooltip label={label}>
      <ActionIcon variant="default" size="md" aria-label={label} onClick={() => scheme.set(next)} disabled={scheme.locked}>
        {computed === 'dark' ? <IconSun size={16} /> : <IconMoon size={16} />}
      </ActionIcon>
    </Tooltip>
  )
}

/** Navigation built from meta.navigation (groups → items; only entities the caller may navigate and read). */
export function KeelNavigation({ onNavigate }: { onNavigate?: () => void }) {
  const meta = useMeta()
  const location = useLocation()
  if (meta.isLoading) return <Loader size="xs" m="md" aria-label={t('shell.loadingNavigation')} />
  if (meta.error) return <ProblemAlert error={meta.error} />
  const current = decodeURIComponent(location.pathname.split('/')[1] ?? '')
  return (
    <Stack gap="md" component="nav" aria-label={t('shell.mainNavigation')}>
      <DashboardNavigation onNavigate={onNavigate} />
      <RuntimeDashboardsNavigation onNavigate={onNavigate} />
      {(meta.data?.navigation ?? []).map((group) => (
        <div key={group.group}>
          <Text fz="xs" className="keel-nav-group" px="sm" mb={4}>
            {group.caption ?? group.group}
          </Text>
          {group.items.map((item) => (
            <NavLink
              key={item.entityId}
              component={Link}
              to={paths.list(item.entityId)}
              label={item.caption}
              active={current === item.entityId}
              leftSection={item.kind === 'telemetry' ? <IconActivity size={16} /> : <IconTable size={16} />}
              onClick={onNavigate}
              aria-current={current === item.entityId ? 'page' : undefined}
            />
          ))}
        </div>
      ))}
      {meta.data?.branding?.canEdit ? (
        <div>
          <NavLink
            component={Link}
            to={paths.branding()}
            label={t('branding.nav')}
            active={location.pathname.endsWith('/_keel/branding')}
            leftSection={<IconBrush size={16} />}
            onClick={onNavigate}
            data-testid="keel-nav-branding"
          />
        </div>
      ) : null}
      <UsersNavigation canAdmin={!!meta.data?.users?.canAdmin} onNavigate={onNavigate} />
      <SchedulesNavigation onNavigate={onNavigate} />
      {meta.data?.administrative && meta.data.securityTools ? (
        <div>
          <NavLink
            component={Link}
            to={paths.security()}
            label={t('security.nav')}
            active={location.pathname.endsWith('/_keel/security')}
            leftSection={<IconShieldLock size={16} />}
            onClick={onNavigate}
            data-testid="keel-nav-security"
          />
        </div>
      ) : null}
    </Stack>
  )
}

/** Header button to the settings page (`/_keel/settings`: the user's preferences and, for administrators, the organization defaults). */
export function SettingsButton() {
  const label = t('settings.nav')
  return (
    <Tooltip label={label}>
      <ActionIcon component={Link} to={paths.settings()} variant="default" size="md" aria-label={label} data-testid="keel-settings-button">
        <IconSettings size={16} />
      </ActionIcon>
    </Tooltip>
  )
}

/**
 * The light / dark toggle (hidden while a preset forces the scheme) and, with {@link KeelThemeProvider}, the theme menu (presets and
 * light / dark / system).
 */
export function ThemeSwitch() {
  const controller = useKeelTheme()
  if (!controller) return <ColorSchemeToggle />
  return (
    <Group gap={6} wrap="nowrap">
      {controller.resolved.forceColorScheme ? null : <ColorSchemeToggle />}
      <ThemeMenu />
    </Group>
  )
}

/**
 * Application shell: header (slot `shell.headerStart`, brand, slots `shell.header`, the alarm bell (with toasts for new critical alarms), live dot, language, theme, settings, user area, slot
 * `shell.headerEnd`), metadata-driven navigation (slot `shell.navFooter` below it), routed content and an optional footer (slot
 * `shell.footer`, shown when something is registered). Header height and navbar width follow the active theme preset. The content
 * applies the view strategy and detail open mode of the user's settings ({@link KeelViewArea}: tabs, drawer, split).
 */
export function KeelShell({ brand, headerRight, palette = true, children }: KeelShellProps) {
  const [opened, { toggle, close }] = useDisclosure()
  const theme = useKeelTheme()?.resolved
  const { registry } = useKeel()
  const footer = registry.slotComponents('shell.footer').length > 0
  return (
    <AppShell
      header={{ height: theme?.headerHeight ?? 48 }}
      navbar={{ width: theme?.navbarWidth ?? 220, breakpoint: 'sm', collapsed: { mobile: !opened } }}
      footer={footer ? { height: 32 } : undefined}
      padding="sm"
      className="keel-shell"
    >
      <AppShell.Header>
        <Group h="100%" px="sm" justify="space-between" wrap="nowrap">
          <Group gap="xs" wrap="nowrap">
            <Burger opened={opened} onClick={toggle} hiddenFrom="sm" size="sm" aria-label={t('shell.toggleNavigation')} />
            <Slot name="shell.headerStart" />
            <KeelBrand fallback={brand} />
          </Group>
          <Group gap="xs" wrap="nowrap">
            {palette ? <CommandPaletteButton /> : null}
            <AppActionsMenu />
            <Slot name="shell.header" />
            <AlarmBell />
            <NotificationBell />
            <ScheduleDialogHost />
            <LiveIndicator />
            <LocaleMenu />
            <ThemeSwitch />
            <SettingsButton />
            <AccountButton />
            {headerRight}
            <Slot name="shell.headerEnd" />
          </Group>
        </Group>
      </AppShell.Header>
      <AppShell.Navbar p="xs">
        <AppShell.Section grow component={ScrollArea}>
          <KeelNavigation onNavigate={close} />
        </AppShell.Section>
        <AppShell.Section>
          <Slot name="shell.navFooter" />
        </AppShell.Section>
      </AppShell.Navbar>
      <AppShell.Main>
        <ViewAsBanner />
        <ZoneHint />
        <KeelViewArea>{children}</KeelViewArea>
      </AppShell.Main>
      {footer ? (
        <AppShell.Footer px="sm" className="keel-footer">
          <Group h="100%" gap="xs" wrap="nowrap">
            <Slot name="shell.footer" />
          </Group>
        </AppShell.Footer>
      ) : null}
      {palette ? <CommandPalette /> : null}
      <AlarmToasts />
    </AppShell>
  )
}
