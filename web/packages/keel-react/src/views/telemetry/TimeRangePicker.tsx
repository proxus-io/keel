import { Group, SegmentedControl, Text } from '@mantine/core'
import type { TimeRange } from '../list/filterModel'
import { presetRange, timeRangePresets } from './timeRange'
import { currentTimeZone, t } from '../../i18n/i18n'
import { ZonedDateTimePicker, dateTimePattern, formatWallPattern } from '../../editors/ZonedDateTimePicker'
import { effectiveZone, instantToWall } from '../../i18n/zone'

export interface TimeRangeValue {
  preset: string | null
  range: TimeRange
}

/**
 * Mandatory time range of telemetry lists: presets (default last 24 h) or a custom from/to, picked in the viewer zone, or in `zone` when
 * the view shows another one (plant time, UTC: wall-clock input is read in the displayed zone).
 */
export function TimeRangePicker({ value, onChange, zone: shown }: { value: TimeRangeValue; onChange: (v: TimeRangeValue) => void; zone?: string }) {
  const zone = effectiveZone(shown ?? currentTimeZone())
  const pattern = dateTimePattern()
  const setCustom = (from: number | null, to: number | null) => {
    if (from === null || to === null) return
    onChange({ preset: null, range: { from: new Date(from).toISOString(), to: new Date(to).toISOString() } })
  }
  const label = (iso: string) => formatWallPattern(instantToWall(Date.parse(iso), zone), pattern)
  return (
    <Group gap="xs" wrap="wrap" data-testid="keel-time-range">
      <Text fz="xs" fw={600}>
        {t('telemetry.timeRange')}
      </Text>
      <SegmentedControl
        size="xs"
        aria-label={t('telemetry.preset')}
        data={[...timeRangePresets.map((p) => ({ value: p.id, label: p.label })), { value: 'custom', label: t('telemetry.custom') }]}
        value={value.preset ?? 'custom'}
        onChange={(id) => (id === 'custom' ? onChange({ ...value, preset: null }) : onChange({ preset: id, range: presetRange(id) }))}
      />
      <ZonedDateTimePicker
        size="xs"
        zone={zone}
        aria-label={t('telemetry.fromAt', { time: label(value.range.from) })}
        instant={value.range.from}
        onInstant={(v) => setCustom(v, Date.parse(value.range.to))}
        w={180}
      />
      <Text fz="xs">to</Text>
      <ZonedDateTimePicker
        size="xs"
        zone={zone}
        aria-label={t('telemetry.toAt', { time: label(value.range.to) })}
        instant={value.range.to}
        onInstant={(v) => setCustom(Date.parse(value.range.from), v)}
        w={180}
      />
    </Group>
  )
}
