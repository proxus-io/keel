import { Button, Group, Modal, Paper, Stack, Switch, Text, Title, Tooltip } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconDeviceFloppy, IconRestore } from '@tabler/icons-react'
import { useState } from 'react'
import { t } from '../i18n/i18n'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { choiceLabel, groupLabel, groupSettings, SettingControl, SettingRow } from './SettingControl'
import { tenantLayerOf, type SettingEntry, type SettingsDocument, type SettingValue, type TenantSettingsLayer } from './settings'
import type { KeelSettingsController } from './SettingsProvider'

const display = (entry: SettingEntry, value: SettingValue): string =>
  value === null ? t('settings.notSet') : typeof value === 'string' && entry.type === 'choice' ? choiceLabel(entry, value) : String(value)

const sameLayer = (a: TenantSettingsLayer, b: TenantSettingsLayer): boolean =>
  JSON.stringify(Object.entries(a.values).sort()) === JSON.stringify(Object.entries(b.values).sort()) &&
  JSON.stringify([...a.locked].sort()) === JSON.stringify([...b.locked].sort())

/**
 * The organization defaults (settings page, `?tab=org`): a value per tenant-scoped setting (empty: the app default applies) and a lock that
 * keeps users from overriding it. Saved as one layer with If-Match, so a concurrent change is reported instead of overwritten.
 */
export function OrgSettingsForm({ settings, document }: { settings: KeelSettingsController; document: SettingsDocument }) {
  const saved = tenantLayerOf(document.settings)
  const [draft, setDraft] = useState<TenantSettingsLayer>(saved)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const [confirmReset, setConfirmReset] = useState(false)
  const entries = document.settings.filter((e) => e.scopes.includes('tenant'))
  const dirty = !sameLayer(draft, saved)

  const setValue = (key: string, value: SettingValue) =>
    setDraft((d) => {
      const values = { ...d.values }
      if (value === null) delete values[key]
      else values[key] = value
      return { ...d, values }
    })
  const setLocked = (key: string, locked: boolean) =>
    setDraft((d) => ({ ...d, locked: locked ? [...d.locked.filter((k) => k !== key), key] : d.locked.filter((k) => k !== key) }))
  const run = async (action: () => Promise<void>, done: string) => {
    setBusy(true)
    setError(null)
    try {
      await action()
      notifications.show({ color: 'green', message: done })
    } catch (e) {
      setError(e)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Stack gap="md" data-testid="keel-settings-org">
      <Text fz="sm" c="dimmed">
        {t('settings.orgIntro')}
      </Text>
      {error ? <ProblemAlert error={error} title={t('settings.saveFailed')} /> : null}
      {groupSettings(entries).map(([group, list]) => (
        <Paper key={group} withBorder p="md" radius="md">
          <Title order={5} mb="xs">
            {groupLabel(group)}
          </Title>
          {list.map((entry) => {
            const value = draft.values[entry.key] ?? null
            const locked = draft.locked.includes(entry.key)
            const fallback = entry.app ?? entry.default
            return (
              <SettingRow
                key={entry.key}
                entry={entry}
                aside={
                  <Text fz="xs" c="dimmed">
                    {t('settings.source.app')}: {display(entry, fallback)}
                  </Text>
                }
              >
                <SettingControl
                  key={`${entry.key}:${String(value)}`}
                  entry={entry}
                  value={value}
                  onChange={(v) => setValue(entry.key, v)}
                  clearable
                  disabled={busy}
                  testId={`keel-setting-input-${entry.key}`}
                />
                <Tooltip label={t('settings.lockHint')}>
                  <Switch
                    size="xs"
                    label={t('settings.lock')}
                    checked={locked}
                    onChange={(e) => setLocked(entry.key, e.currentTarget.checked)}
                    disabled={busy || !entry.scopes.includes('user')}
                    data-testid={`keel-setting-lock-${entry.key}`}
                  />
                </Tooltip>
              </SettingRow>
            )
          })}
        </Paper>
      ))}
      <Group>
        <Button
          leftSection={<IconDeviceFloppy size={16} />}
          disabled={!dirty}
          loading={busy}
          onClick={() => void run(() => settings.saveTenant(draft), t('settings.saved'))}
          data-testid="keel-settings-org-save"
        >
          {t('settings.orgSave')}
        </Button>
        <Button variant="default" color="red" leftSection={<IconRestore size={16} />} disabled={busy || document.tenantVersion === 0} onClick={() => setConfirmReset(true)} data-testid="keel-settings-org-reset">
          {t('settings.orgReset')}
        </Button>
      </Group>
      <Modal opened={confirmReset} onClose={() => setConfirmReset(false)} title={t('settings.orgReset')} data-testid="keel-settings-org-reset-dialog">
        <Stack>
          <Text fz="sm">{t('settings.orgResetConfirm')}</Text>
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setConfirmReset(false)}>
              {t('common.cancel')}
            </Button>
            <Button
              color="red"
              onClick={() => {
                setConfirmReset(false)
                void run(() => settings.resetTenant(), t('settings.orgResetDone'))
              }}
              data-testid="keel-settings-org-reset-confirm"
            >
              {t('settings.orgReset')}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  )
}
