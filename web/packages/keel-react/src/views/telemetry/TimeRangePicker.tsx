import { Group, SegmentedControl, Text } from '@mantine/core'
import { DateTimePicker } from '@mantine/dates'
import dayjs from 'dayjs'
import type { TimeRange } from '../list/filterModel'
import { presetRange, timeRangePresets } from './timeRange'
import { t } from '../../i18n/i18n'

export interface TimeRangeValue {
  preset: string | null
  range: TimeRange
}

/** Mandatory time range of telemetry lists: presets (default last 24 h) or a custom from/to. */
export function TimeRangePicker({ value, onChange }: { value: TimeRangeValue; onChange: (v: TimeRangeValue) => void }) {
  const setCustom = (from: string | null, to: string | null) => {
    if (!from || !to) return
    onChange({ preset: null, range: { from: dayjs(from).toISOString(), to: dayjs(to).toISOString() } })
  }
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
      <DateTimePicker
        size="xs"
        aria-label={t('telemetry.fromAt', { time: dayjs(value.range.from).format('YYYY-MM-DD HH:mm') })}
        valueFormat="YYYY-MM-DD HH:mm"
        value={new Date(value.range.from)}
        onChange={(v) => setCustom(v, value.range.to)}
        w={160}
      />
      <Text fz="xs">to</Text>
      <DateTimePicker
        size="xs"
        aria-label={t('telemetry.toAt', { time: dayjs(value.range.to).format('YYYY-MM-DD HH:mm') })}
        valueFormat="YYYY-MM-DD HH:mm"
        value={new Date(value.range.to)}
        onChange={(v) => setCustom(value.range.from, v)}
        w={160}
      />
    </Group>
  )
}
