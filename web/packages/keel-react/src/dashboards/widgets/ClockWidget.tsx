// Clock: the time in a zone (viewer / tenant / UTC / IANA), large tabular digits; with an object (entity + id) its business zone,
// current shift and production day from the business-time API.

import { Badge, Group, Text } from '@mantine/core'
import { useEffect, useState } from 'react'
import { useBusinessTime } from '../../api/calendarsApi'
import { useMeta } from '../../api/hooks'
import { formatInZone, shortDate, viewerZone } from '../../calendar/siteTime'
import { currentFormatLocale, t } from '../../i18n/i18n'
import { effectiveZone, isValidTimeZone } from '../../i18n/zone'
import type { WidgetRenderProps } from '../registry'
import { optionsOf } from './widgetOptions'

/** The IANA zone of a clock setting. */
export const clockZone = (zone: string, tenant: string | undefined): string =>
  zone === 'utc' ? 'UTC' : zone === 'tenant' ? effectiveZone(tenant ?? viewerZone()) : isValidTimeZone(zone) ? zone : viewerZone()

const useNow = (stepMs: number): number => {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), stepMs)
    return () => clearInterval(timer)
  }, [stepMs])
  return now
}

export function ClockWidgetView({ widget, width, height }: WidgetRenderProps) {
  const o = optionsOf('clock', widget)
  const meta = useMeta()
  const now = useNow(o.showSeconds ? 1000 : 15_000)
  const business = useBusinessTime(o.entity ?? '', o.id ?? '', !!o.entity && !!o.id)
  const bt = business.data
  const zone = bt?.timeZone && isValidTimeZone(bt.timeZone) ? bt.timeZone : clockZone(o.zone, meta.data?.tenantTimeZone)
  const time = formatInZone(now, zone, currentFormatLocale(), { hour: '2-digit', minute: '2-digit', ...(o.showSeconds ? { second: '2-digit' } : {}) })
  const date = formatInZone(now, zone, currentFormatLocale(), { weekday: 'long', day: 'numeric', month: 'long' })
  const size = Math.max(18, Math.min(height * 0.42, width / Math.max(5, time.length * 0.62)))
  return (
    <div className="keel-dash-clock" data-testid="keel-dash-clock" role="timer" aria-live="off" aria-label={`${time} ${zone}`}>
      <time className="keel-dash-clock-time keel-dash-num" style={{ fontSize: size }} dateTime={new Date(now).toISOString()}>{time}</time>
      {o.showDate ? <Text className="keel-dash-clock-date" fz={Math.max(12, size * 0.22)}>{date}</Text> : null}
      <Group gap={6} justify="center" wrap="wrap">
        <Text fz="xs" c="dimmed">{zone}</Text>
        {bt?.shift ? <Badge variant="light" radius="sm" tt="none" data-testid="keel-dash-clock-shift">{t('businessTime.shift', { shift: bt.shift.name })}</Badge> : null}
        {bt ? <Badge variant="default" radius="sm" tt="none">{t('businessTime.productionDay', { date: shortDate(bt.productionDate) })}</Badge> : null}
      </Group>
    </div>
  )
}
