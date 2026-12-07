import { Alert, Button, Group, Text } from '@mantine/core'
import { IconClock } from '@tabler/icons-react'
import { useState } from 'react'
import { t } from '../i18n/i18n'
import { browserTimeZone, zoneDiffersFromBrowser } from '../i18n/zone'
import { SETTING_KEYS } from '../settings/settings'
import { useSettingsController } from '../settings/SettingsProvider'

const DISMISS_KEY = 'keel.zoneHint'

const dismissed = (pair: string): boolean => {
  try {
    return globalThis.localStorage?.getItem(DISMISS_KEY) === pair
  } catch {
    return false
  }
}

/**
 * A one-time hint when the user's own `time.zone` setting differs from this device's zone: "Your profile says X, this device is in Y".
 * "Use Y" saves the device's zone as the user's setting, "Keep X" dismisses the hint for this pair of zones. Users without their own
 * setting never see it: the server already shows them the device's zone (X-Keel-Time-Zone), and a locked organization zone is final.
 */
export function ZoneHint() {
  const settings = useSettingsController()
  const device = browserTimeZone()
  const zone = settings?.resolved[SETTING_KEYS.timeZone]
  const profile = zone?.source === 'user' && !zone.locked && typeof zone.value === 'string' ? zone.value : null
  const pair = `${profile ?? ''}>${device}`
  const [hiddenPair, setHiddenPair] = useState<string | null>(null)
  const show = hiddenPair !== pair && !dismissed(pair) && !!profile && !!settings?.server && settings.canEditUser && zoneDiffersFromBrowser(profile)
  const timeZone = profile
  const setUser = settings?.setUser
  if (!show || !setUser || !timeZone) return null
  const dismiss = () => {
    try {
      globalThis.localStorage?.setItem(DISMISS_KEY, pair)
    } catch {
      // storage unavailable: hidden for this page
    }
    setHiddenPair(pair)
  }
  return (
    <Alert variant="light" color="blue" icon={<IconClock size={16} />} py={6} mb="xs" data-testid="keel-zone-hint" withCloseButton={false}>
      <Group justify="space-between" gap="xs" wrap="wrap">
        <Text fz="sm">{t('zone.hint', { zone: timeZone, device })}</Text>
        <Group gap="xs">
          <Button size="compact-xs" data-testid="keel-zone-hint-use" onClick={() => {
            dismiss()
            void setUser(SETTING_KEYS.timeZone, device)
          }}>
            {t('zone.useDevice', { device })}
          </Button>
          <Button size="compact-xs" variant="subtle" data-testid="keel-zone-hint-keep" onClick={dismiss}>
            {t('zone.keep', { zone: timeZone })}
          </Button>
        </Group>
      </Group>
    </Alert>
  )
}
