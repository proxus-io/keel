import { Anchor, Stack, Text } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useQueryClient } from '@tanstack/react-query'
import { useNavigate } from '@tanstack/react-router'
import { useEffect } from 'react'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { formatAlarmTime } from '../calendar/siteTime'
import { useSettingsController } from '../settings/SettingsProvider'
import { paths } from '../shell/paths'
import { subscribeAlarms } from './alarmBus'
import { alarmKeys, useAlarmsMeta } from './alarmHooks'
import { alarmsApi, shouldToast } from './alarmModel'

/** User setting that mutes the toasts (registered by the server when the model declares alarm rules). */
export const ALARM_TOASTS_SETTING = 'alarms.toasts'

/**
 * Pop-ups for new critical alarms raised while the app is open (not for the caller's own actions): the alarm is read through the secured
 * API (the stream carries no texts), shown for 12 s with a link to the console. Muted by the user setting `alarms.toasts`; Mantine
 * honours reduced motion for the transition.
 */
export function AlarmToasts() {
  const meta = useAlarmsMeta()
  const settings = useSettingsController()
  const muted = settings?.resolved[ALARM_TOASTS_SETTING]?.value === false
  const { client } = useKeel()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const enabled = meta !== undefined
  useEffect(() => {
    if (!enabled) return
    return subscribeAlarms((alarm) => {
      const id = alarm.id
      if (!shouldToast(alarm, muted) || id === null) return
      void queryClient
        .fetchQuery({ queryKey: alarmKeys.detail(id), queryFn: ({ signal }) => alarmsApi(client).get(id, signal), staleTime: 5_000 })
        .then((detail) => {
          const a = detail.alarm
          if (a.shelved || a.state !== 'active') return
          notifications.show({
            id: `keel-alarm-${id}`,
            color: 'red',
            autoClose: 12_000,
            title: t('alarms.toastTitle', { caption: a.caption }),
            message: (
              <Stack gap={2} data-testid="keel-alarm-toast" data-alarm-id={id}>
                <Text fz="sm">{a.message}</Text>
                <Text fz="xs" c="dimmed" data-testid="keel-alarm-toast-time">{formatAlarmTime(a.lastRaisedAt, a.timeZone)}</Text>
                <Anchor fz="sm" onClick={() => {
                  notifications.hide(`keel-alarm-${id}`)
                  void navigate({ to: paths.alarms({ alarm: id }) })
                }}>
                  {t('alarms.open')}
                </Anchor>
              </Stack>
            ),
          })
        })
        .catch(() => undefined) // gone or no longer visible: no toast
    })
  }, [enabled, muted, client, queryClient, navigate])
  return null
}
