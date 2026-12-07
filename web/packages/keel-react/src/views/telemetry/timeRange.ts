import type { TimeRange } from '../list/filterModel'
import { t } from '../../i18n/i18n'

export interface TimeRangePreset {
  id: string
  label: string
  ms: number
}

/** Presets; telemetry row queries are limited by the server (Keel:Query:MaxTelemetryRowRangeDays, default 31). */
export const timeRangePresets: readonly TimeRangePreset[] = [
  { id: '1h', get label() { return t('telemetry.lastHour') }, ms: 3_600_000 },
  { id: '24h', get label() { return t('telemetry.last24h') }, ms: 86_400_000 },
  { id: '7d', get label() { return t('telemetry.last7d') }, ms: 7 * 86_400_000 },
  { id: '30d', get label() { return t('telemetry.last30d') }, ms: 30 * 86_400_000 },
]

export const DEFAULT_PRESET = '24h'

/** Range ending now, rounded to the minute so the query key (and cursor binding) stays stable while scrolling. */
export const presetRange = (presetId: string, now: number = Date.now()): TimeRange => {
  const preset = timeRangePresets.find((p) => p.id === presetId) ?? timeRangePresets[1]!
  const to = Math.ceil(now / 60_000) * 60_000
  return { from: new Date(to - preset.ms).toISOString(), to: new Date(to).toISOString() }
}

/**
 * The range a refresh should query: a relative preset ("Last 24 hours") is re-anchored to now so new readings appear; null
 * when nothing moves (a custom range, or the same minute — ranges are minute-rounded) and the current query is refetched.
 */
export const refreshedRange = (value: { preset: string | null; range: TimeRange }, now: number = Date.now()): TimeRange | null => {
  if (!value.preset) return null
  const range = presetRange(value.preset, now)
  return range.from === value.range.from && range.to === value.range.to ? null : range
}
