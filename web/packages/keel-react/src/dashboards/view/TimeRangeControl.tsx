// Time range picker of the viewer: quick ranges (relative, calendar, shift / production-day tokens resolved by the server), a
// custom absolute range in the displayed zone, the zone switch (plant time / my time / UTC), and the refresh picker.

import { Badge, Button, Divider, Group, Menu, Popover, SimpleGrid, Stack, Text, UnstyledButton } from '@mantine/core'
import { IconCalendarClock, IconChevronDown, IconRefresh } from '@tabler/icons-react'
import { useState } from 'react'
import type { ZoneMode } from '../../api/calendarTypes'
import { formatInZone, viewerZone } from '../../calendar/siteTime'
import { ZonedDateTimePicker } from '../../editors/ZonedDateTimePicker'
import { t } from '../../i18n/i18n'
import { effectiveZone, isValidTimeZone } from '../../i18n/zone'
import { ZoneModeSwitch } from '../../views/trend/ZoneModeSwitch'
import type { DashboardTime } from '../model/doc'

export const RELATIVE_RANGES = ['now-5m', 'now-15m', 'now-1h', 'now-6h', 'now-12h', 'now-24h', 'now-7d', 'now-30d']
export const CALENDAR_RANGES = ['today', 'yesterday', 'thisWeek', 'lastWeek', 'thisMonth', 'lastMonth']
export const BUSINESS_RANGES = ['thisShift', 'lastShift', 'productionDay', 'lastProductionDay']
export const REFRESH_CHOICES = [0, 5, 10, 30, 60, 300, 900]

export type PickedTime = { from: string; to?: string; zone?: string }

/** The label of a range token (falls back to the token). */
export const rangeLabel = (token: string): string => {
  const text = t(`dashview.range.${token}`)
  return text === `dashview.range.${token}` ? token : text
}

/** The picker button text: the quick range's name, else the absolute range in the displayed zone. */
export const timeText = (time: PickedTime, zone: string): string => {
  if (!time.to || time.to === 'now') return rangeLabel(time.from)
  const fmt = (v: string) => (Number.isNaN(Date.parse(v)) ? v : formatInZone(v, zone))
  return `${fmt(time.from)} – ${fmt(time.to)}`
}

export const refreshLabel = (seconds: number): string =>
  seconds <= 0 ? t('dashview.refresh.off') : seconds < 60 ? t('dashview.refresh.seconds', { n: seconds }) : t('dashview.refresh.minutes', { n: Math.round(seconds / 60) })

const asZoneMode = (zone: string | undefined): ZoneMode => (zone === 'viewer' || zone === 'utc' || zone === 'tenant' ? zone : 'business')

export function TimeRangeControl({ time, docTime, onChange, business }: {
  time: PickedTime
  docTime: DashboardTime
  onChange: (time: PickedTime) => void
  /** Offer the plant-time switch (the dashboard reads entities with a business zone). */
  business: boolean
}) {
  const [opened, setOpened] = useState(false)
  const zone = time.zone === 'utc' ? 'UTC' : time.zone && isValidTimeZone(time.zone) ? time.zone : viewerZone()
  const [from, setFrom] = useState<number | null>(null)
  const [to, setTo] = useState<number | null>(null)
  const quick = docTime.quickRanges?.length ? docTime.quickRanges : null
  const groups: [string, string[]][] = quick
    ? [['dashview.range.group.quick', quick]]
    : [['dashview.range.group.relative', RELATIVE_RANGES], ['dashview.range.group.calendar', CALENDAR_RANGES], ['dashview.range.group.business', BUSINESS_RANGES]]
  const pick = (from: string, to?: string) => {
    onChange({ from, ...(to ? { to } : {}), ...(time.zone ? { zone: time.zone } : {}) })
    setOpened(false)
  }
  const disabled = docTime.editable === false
  return (
    <Group gap={6} wrap="nowrap">
      <Popover opened={opened} onChange={setOpened} position="bottom-end" shadow="md" width={540} withinPortal trapFocus>
        <Popover.Target>
          <Button variant="default" size="xs" disabled={disabled} leftSection={<IconCalendarClock size={14} />} rightSection={<IconChevronDown size={12} />}
            onClick={() => {
              const now = Date.now()
              setFrom(Date.parse(time.from) || now - 6 * 3600e3)
              setTo(time.to ? Date.parse(time.to) || now : now)
              setOpened((o) => !o)
            }} data-testid="keel-dash-time" aria-label={t('dashview.time.label')}>
            <span className="keel-dash-time-text">{timeText(time, zone)}</span>
          </Button>
        </Popover.Target>
        <Popover.Dropdown p="sm">
          <SimpleGrid cols={{ base: 1, xs: 2 }} spacing="md">
            <Stack gap={8}>
              {groups.map(([label, tokens]) => (
                <div key={label}>
                  <Text fz="xs" fw={600} c="dimmed" tt="uppercase" mb={4}>{t(label)}</Text>
                  <div className="keel-dash-quick">
                    {tokens.map((token) => (
                      <UnstyledButton key={token} className="keel-dash-quick-item" data-active={(time.from === token && (!time.to || time.to === 'now')) || undefined}
                        onClick={() => pick(token, token.startsWith('now-') ? 'now' : undefined)}>
                        {rangeLabel(token)}
                      </UnstyledButton>
                    ))}
                  </div>
                </div>
              ))}
            </Stack>
            <Stack gap={8}>
              <Text fz="xs" fw={600} c="dimmed" tt="uppercase">{t('dashview.range.custom')}</Text>
              <ZonedDateTimePicker size="xs" zone={effectiveZone(zone)} label={t('common.from')} instant={from} onInstant={(v) => setFrom(v)} />
              <ZonedDateTimePicker size="xs" zone={effectiveZone(zone)} label={t('dashview.range.to')} instant={to} onInstant={(v) => setTo(v)} />
              <Button size="xs" disabled={from === null || to === null || from >= to}
                onClick={() => from !== null && to !== null && pick(new Date(from).toISOString(), new Date(to).toISOString())}>
                {t('common.apply')}
              </Button>
              {business ? (
                <>
                  <Divider />
                  <Text fz="xs" fw={600} c="dimmed" tt="uppercase">{t('zoneMode.label')}</Text>
                  <ZoneModeSwitch value={asZoneMode(time.zone)} onChange={(mode) => onChange({ ...time, zone: mode })} />
                </>
              ) : null}
            </Stack>
          </SimpleGrid>
        </Popover.Dropdown>
      </Popover>
    </Group>
  )
}

export function RefreshPicker({ value, onChange, live, onRefresh, refreshing }: {
  value: number
  onChange: (seconds: number) => void
  /** The dashboard streams (some widget is live and the stream is connected). */
  live: boolean
  onRefresh: () => void
  refreshing: boolean
}) {
  return (
    <Group gap={0} wrap="nowrap" className="keel-dash-refresh">
      <Button variant="default" size="xs" onClick={onRefresh} aria-label={t('dashview.refresh.now')} className="keel-dash-refresh-now" loading={refreshing}
        data-testid="keel-dash-refresh">
        <IconRefresh size={14} />
      </Button>
      <Menu position="bottom-end" withinPortal>
        <Menu.Target>
          <Button variant="default" size="xs" className="keel-dash-refresh-menu" rightSection={<IconChevronDown size={12} />} aria-label={t('dashview.refresh.label')}
            data-testid="keel-dash-refresh-interval">
            {live ? <Badge size="xs" color="red" variant="filled" className="keel-dash-live-badge" mr={4}>{t('dashview.liveBadge')}</Badge> : null}
            {value > 0 ? refreshLabel(value) : live ? null : refreshLabel(0)}
          </Button>
        </Menu.Target>
        <Menu.Dropdown>
          {REFRESH_CHOICES.map((s) => (
            <Menu.Item key={s} onClick={() => onChange(s)} data-active={s === value || undefined} fw={s === value ? 600 : undefined}>{refreshLabel(s)}</Menu.Item>
          ))}
        </Menu.Dropdown>
      </Menu>
    </Group>
  )
}
