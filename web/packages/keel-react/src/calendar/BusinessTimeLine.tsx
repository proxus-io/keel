import { Badge, Group, Text, Tooltip } from '@mantine/core'
import { IconClockHour4 } from '@tabler/icons-react'
import { useBusinessTime } from '../api/calendarsApi'
import { t } from '../i18n/i18n'
import { businessTimeParts } from './siteTime'

/**
 * "Local time at site: 14:03 · Europe/Berlin (UTC+01:00) · production day 7 Dec · Early shift" on the detail view of an object whose
 * entity has a business zone (`GET …/business-time`, refreshed every minute). Times are in the SITE zone, formatted in the formatting
 * locale. Hidden without a word when the server answers 404 / 403 or fails.
 */
export function BusinessTimeLine({ entityId, id }: { entityId: string; id: string }) {
  const query = useBusinessTime(entityId, id)
  const bt = query.data
  if (!bt || query.isError) return null
  const p = businessTimeParts(bt)
  return (
    <Group gap={6} wrap="wrap" fz="sm" data-testid="keel-business-time" data-zone={bt.timeZone} role="status" aria-live="off">
      <IconClockHour4 size={14} aria-hidden />
      <Text fz="sm">
        {t('businessTime.label')}{' '}
        <Text component="time" fw={600} fz="sm" dateTime={bt.local} data-testid="keel-business-time-clock">{p.time}</Text>
      </Text>
      <Tooltip label={p.tenantZone ? t('businessTime.tenantZone') : t('businessTime.objectZone')}>
        <Text fz="sm" c="dimmed" data-testid="keel-business-time-zone">· {p.zone} ({p.offset})</Text>
      </Tooltip>
      <Text fz="sm" c="dimmed">· {t('businessTime.productionDay', { date: p.productionDay })}</Text>
      {p.shift ? (
        <Badge variant="light" size="sm" radius="sm" tt="none" data-testid="keel-business-time-shift">
          {t('businessTime.shift', { shift: p.shift })}
        </Badge>
      ) : null}
      {p.holiday ? (
        <Badge variant="light" color="orange" size="sm" radius="sm" tt="none">{t('businessTime.holiday', { name: p.holiday })}</Badge>
      ) : !p.workingDay ? (
        <Badge variant="light" color="gray" size="sm" radius="sm" tt="none">{t('businessTime.nonWorking')}</Badge>
      ) : null}
    </Group>
  )
}
