import { Alert, Button, Group, Text } from '@mantine/core'
import { IconClock } from '@tabler/icons-react'
import { useState } from 'react'
import { useMeta } from '../api/hooks'
import { t } from '../i18n/i18n'
import { useI18n } from '../i18n/I18nContext'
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
 * A one-time hint when this device's time zone differs from the zone times are shown in and the user never chose one (the zone comes
 * from the profile claim, the organization or the install default): "Use my device's zone" saves `time.zone` as the user's setting,
 * "Keep" dismisses it for this pair of zones. The browser's zone is never applied silently.
 */
export function ZoneHint() {
  const { timeZone } = useI18n()
  const meta = useMeta()
  const settings = useSettingsController()
  const device = browserTimeZone()
  const pair = `${timeZone ?? ''}>${device}`
  const [hidden, setHidden] = useState(() => dismissed(pair))
  const zone = settings?.resolved[SETTING_KEYS.timeZone]
  const source = meta.data?.timeZoneSource
  const show =
    !hidden && !!timeZone && source !== undefined && source !== 'user' && zone?.source !== 'user' && !zone?.locked &&
    !!settings?.server && settings.canEditUser && settings.entries.some((e) => e.key === SETTING_KEYS.timeZone) && zoneDiffersFromBrowser(timeZone)
  const setUser = settings?.setUser
  if (!show || !setUser || !timeZone) return null
  const dismiss = () => {
    try {
      globalThis.localStorage?.setItem(DISMISS_KEY, pair)
    } catch {
      // storage unavailable: hidden for this page
    }
    setHidden(true)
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
