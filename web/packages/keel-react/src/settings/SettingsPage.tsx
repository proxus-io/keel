import { ActionIcon, Alert, Badge, Button, Group, Paper, Stack, Tabs, Text, Title, Tooltip } from '@mantine/core'
import { IconInfoCircle, IconLock, IconRestore, IconSettings } from '@tabler/icons-react'
import { useLocation, useNavigate } from '@tanstack/react-router'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { useI18n } from '../i18n/I18nContext'
import { useKeelTheme } from '../theme/KeelThemeProvider'
import { OrgSettingsForm } from './OrgSettingsForm'
import { groupLabel, groupSettings, SettingControl, SettingRow } from './SettingControl'
import { SETTING_KEYS, type SettingSource, type SettingValue } from './settings'
import { useSettingsController, type KeelSettingsController } from './SettingsProvider'
import { useColorSchemeChoice } from './SettingsSync'

const SOURCE_COLOR: Record<SettingSource, string> = { force: 'grape', user: 'blue', device: 'cyan', tenant: 'teal', app: 'gray', default: 'gray' }

/** The caller's own preferences: every user-scoped setting with where its value comes from; locked ones are read-only. */
function UserSettings({ settings }: { settings: KeelSettingsController }) {
  const theme = useKeelTheme()
  const scheme = useColorSchemeChoice()
  const i18n = useI18n()
  const entries = settings.entries.filter((e) => e.scopes.includes('user'))
  const change = (key: string, value: SettingValue) => {
    if (key === SETTING_KEYS.theme && theme) theme.setPreset(typeof value === 'string' ? value : null)
    else if (key === SETTING_KEYS.colorScheme && value !== null) scheme.set(value as 'light' | 'dark' | 'auto')
    else if (key === SETTING_KEYS.locale && typeof value === 'string') i18n.setLocale(value)
    else void settings.setUser(key, value)
  }
  const resetAll = async () => {
    await settings.resetUser()
    theme?.adoptPreset(null)
  }
  const personal = entries.some((e) => {
    const source = settings.resolved[e.key]?.source
    return source === 'user' || source === 'device'
  })
  return (
    <Stack gap="md">
      <Text fz="sm" c="dimmed">
        {t('settings.intro')}
      </Text>
      {groupSettings(entries).map(([group, list]) => (
        <Paper key={group} withBorder p="md" radius="md">
          <Title order={5} mb="xs">
            {groupLabel(group)}
          </Title>
          {list.map((entry) => {
            const resolved = settings.resolved[entry.key]
            // The theme field shows the active preset also when it comes from the app (no stored value).
            const value = resolved?.value ?? (entry.key === SETTING_KEYS.theme ? (theme?.presetId ?? null) : null)
            const source = resolved?.source ?? 'default'
            const locked = resolved?.locked ?? false
            const own = source === 'user' || source === 'device'
            return (
              <SettingRow
                key={entry.key}
                entry={entry}
                aside={
                  <Group gap={6}>
                    <Badge size="xs" variant="light" color={SOURCE_COLOR[source]} data-testid={`keel-setting-source-${entry.key}`} data-source={source}>
                      {t(`settings.source.${source}`)}
                    </Badge>
                    {locked ? (
                      <Tooltip label={t('settings.locked')}>
                        <IconLock size={14} aria-label={t('settings.locked')} data-testid={`keel-setting-locked-${entry.key}`} />
                      </Tooltip>
                    ) : null}
                  </Group>
                }
              >
                <SettingControl
                  key={`${entry.key}:${String(value)}`}
                  entry={entry}
                  value={value}
                  onChange={(v) => change(entry.key, v)}
                  disabled={locked || !settings.canEditUser}
                  testId={`keel-setting-input-${entry.key}`}
                />
                <Tooltip label={t('settings.reset')}>
                  <ActionIcon
                    variant="subtle"
                    color="gray"
                    aria-label={t('settings.reset')}
                    disabled={!own || locked || !settings.canEditUser}
                    onClick={() => (entry.key === SETTING_KEYS.theme && theme ? theme.setPreset(null) : void settings.setUser(entry.key, null))}
                    data-testid={`keel-setting-reset-${entry.key}`}
                  >
                    <IconRestore size={16} />
                  </ActionIcon>
                </Tooltip>
              </SettingRow>
            )
          })}
        </Paper>
      ))}
      <Group>
        <Button variant="default" leftSection={<IconRestore size={16} />} disabled={!personal || !settings.canEditUser} onClick={() => void resetAll()} data-testid="keel-settings-reset-all">
          {t('settings.resetAll')}
        </Button>
      </Group>
    </Stack>
  )
}

/**
 * The settings page (route `/_keel/settings`): "My preferences" (theme, color scheme, view strategy, detail open mode, page size,
 * language; each with its source and lock state) and, for users who may edit them (administrators, `AllowSettings`), "Organization
 * defaults" (`?tab=org`) with a lock per setting. Changes apply at once.
 */
export function SettingsPage() {
  const settings = useSettingsController()
  const { viewAs } = useKeel()
  const location = useLocation()
  const navigate = useNavigate()
  const search = location.search as Record<string, unknown>
  if (!settings) return null
  const org = settings.canEditTenant && search.tab === 'org'
  const setTab = (tab: string | null) => void navigate({ to: location.pathname, search: (tab === 'org' ? { tab: 'org' } : {}) as never, replace: true })
  return (
    <Stack gap="md" maw={900} data-testid="keel-settings-page">
      <Group gap="xs">
        <IconSettings size={22} aria-hidden />
        <Title order={3}>{t('settings.title')}</Title>
      </Group>
      {!settings.server ? (
        <Alert variant="light" color="gray" icon={<IconInfoCircle size={16} />} data-testid="keel-settings-local">
          {t('settings.localOnly')}
        </Alert>
      ) : null}
      {viewAs ? (
        <Alert variant="light" color="yellow" icon={<IconInfoCircle size={16} />} data-testid="keel-settings-view-as">
          {t('settings.viewAs')}
        </Alert>
      ) : null}
      {settings.canEditTenant ? (
        <Tabs value={org ? 'org' : 'user'} onChange={setTab} keepMounted={false}>
          <Tabs.List mb="md">
            <Tabs.Tab value="user" data-testid="keel-settings-tab-user">
              {t('settings.mine')}
            </Tabs.Tab>
            <Tabs.Tab value="org" data-testid="keel-settings-tab-org">
              {t('settings.org')}
            </Tabs.Tab>
          </Tabs.List>
          <Tabs.Panel value="user">
            <UserSettings settings={settings} />
          </Tabs.Panel>
          <Tabs.Panel value="org">{settings.document ? <OrgSettingsForm key={settings.document.tenantVersion} settings={settings} document={settings.document} /> : null}</Tabs.Panel>
        </Tabs>
      ) : (
        <UserSettings settings={settings} />
      )}
    </Stack>
  )
}
