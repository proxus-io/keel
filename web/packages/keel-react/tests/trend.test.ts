import { DEFAULT_THEME, mergeMantineTheme } from '@mantine/core'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { chartColors } from '../src/views/telemetry/chartColors'
import { KeelClient } from '../src/api/client'
import type { EntityMeta, MetaDocument } from '../src/api/types'
import { seriesLabel, type SeriesResult, type TrendChartMeta } from '../src/api/trendTypes'
import { setI18n } from '../src/i18n/i18n'
import { lineName } from '../src/views/trend/TrendChart'
import { scopedCharts } from '../src/views/trend/TrendPanel'
import {
  activeIndex, bucketRangeText, chartSpecs, chartsOf, fallbackChart, initialPreset, panWindow, presetWindow, shapeTrend, trendCsv, zoomWindow,
} from '../src/views/trend/trendModel'
import { sensorReading } from './fixtures'

afterEach(() => setI18n({ locale: 'en', timeZone: null, requested: null }))

const chart: TrendChartMeta = {
  name: 'Values', caption: 'Values', members: ['Value'], aggregate: 'avg', envelope: true, splitBy: 'Metric', scope: 'DeviceId',
  scopeEntity: 'Telemetry.Device', defaultRange: '7d',
}
const entity: EntityMeta = {
  ...sensorReading,
  trendCharts: [chart],
  members: sensorReading.members.map((m) => (m.name === 'Value' ? { ...m, unit: '°C' } : m)),
}

const H = 3_600_000
const T0 = Date.UTC(2026, 11, 6, 0)
const result: SeriesResult = {
  bucket: '1h', bucketMs: H, calendar: false, timeZone: 'UTC', from: new Date(T0).toISOString(), to: new Date(T0 + 3 * H).toISOString(),
  times: [T0, T0 + H, T0 + 2 * H], splitBy: 'Metric', truncated: true,
  series: [
    { key: 'temperature', other: false, count: [2, 0, 1], values: { 'Avg(Value)': [21, null, 30], 'Min(Value)': [20, null, 30], 'Max(Value)': [22, null, 30] } },
    { key: null, other: true, count: [1, 0, 0], values: { 'Avg(Value)': [5, null, null], 'Min(Value)': [5, null, null], 'Max(Value)': [5, null, null] } },
  ],
}

describe('trend model', () => {
  it('requests the aggregate plus the min/max envelope per member', () => {
    expect(chartSpecs(chart)).toEqual([{ field: 'Value', fn: 'avg' }, { field: 'Value', fn: 'min' }, { field: 'Value', fn: 'max' }])
    expect(chartSpecs({ ...chart, aggregate: 'sum' })).toEqual([{ field: 'Value', fn: 'sum' }])
    expect(chartSpecs({ ...chart, envelope: false, members: ['Value', 'Quality'] })).toHaveLength(2)
    expect(seriesLabel({ field: 'Value', fn: 'last' })).toBe('Last(Value)')
  })

  it('shapes dense rows with gaps as null and merges empty buckets into gap ranges', () => {
    const data = shapeTrend(result, chart, entity)
    expect(data.lines.map((l) => [l.key, l.splitKey, l.other, l.unit])).toEqual([
      ['g0_Value', 'temperature', false, '°C'],
      ['g1_Value', null, true, '°C'],
    ])
    expect(data.rows.map((r) => r['g0_Value'])).toEqual([21, null, 30])
    expect(data.rows[0]!['g0_Value_band']).toEqual([20, 22])
    expect(data.rows[1]!['g0_Value_band']).toBeNull()
    expect(data.rows[2]!.end).toBe(T0 + 3 * H)
    expect(data.gaps).toEqual([[T0 + H, T0 + 2 * H]])
    expect(data.empty).toBe(false)
    expect(shapeTrend({ ...result, series: [] }, chart, entity).empty).toBe(true)
  })

  it('names lines by split key, "Others" and the member unit', () => {
    const [temp, others] = shapeTrend(result, chart, entity).lines
    expect(lineName(temp!, entity, false)).toBe('temperature')
    expect(lineName(others!, entity, false)).toBe('Others')
    expect(lineName({ ...temp!, splitKey: null }, entity, false)).toBe('Value (°C)')
    setI18n({ locale: 'tr' })
    expect(lineName(others!, entity, false)).toBe('Diğerleri')
  })

  it('exports CSV per key and bucket with empty gap cells and neutralised formulas', () => {
    const csv = trendCsv({ ...result, series: [{ ...result.series[0]!, key: '=cmd()' }, result.series[1]!] }, chartSpecs(chart))
    const lines = csv.trimEnd().split('\r\n')
    expect(lines[0]).toBe('bucketStart,bucketEnd,Metric,count,Avg(Value),Min(Value),Max(Value)')
    expect(lines[1]).toBe("2026-12-06T00:00:00.000Z,2026-12-06T01:00:00.000Z,'=cmd(),2,21,20,22")
    expect(lines[2]).toBe("2026-12-06T01:00:00.000Z,2026-12-06T02:00:00.000Z,'=cmd(),0,,,")
    expect(lines[4]).toBe('2026-12-06T00:00:00.000Z,2026-12-06T01:00:00.000Z,(others),1,5,5,5')
    expect(lines).toHaveLength(7)
  })

  it('anchors presets to the minute, pans without passing now and zooms to whole buckets', () => {
    const now = Date.UTC(2026, 11, 6, 12, 0, 30)
    const w = presetWindow('1h', now)
    expect([w.from, w.to]).toEqual([Date.UTC(2026, 11, 6, 11, 1), Date.UTC(2026, 11, 6, 12, 1)])
    expect(panWindow(w, -1, now)).toEqual({ preset: null, from: w.from - 30 * 60_000, to: w.to - 30 * 60_000 })
    expect(panWindow(w, 1, now)).toEqual({ preset: null, from: w.from, to: w.to })
    expect(zoomWindow(T0 + H, T0, H)).toEqual({ preset: null, from: T0, to: T0 + 2 * H })
    expect(zoomWindow(T0, T0, 1000)).toBeNull()
  })

  it('reads the active row index of Recharts 2 (number) and 3 (string) events', () => {
    expect(activeIndex(3)).toBe(3)
    expect(activeIndex('12')).toBe(12)
    expect(activeIndex(undefined)).toBeNull()
    expect(activeIndex('-1')).toBeNull()
    expect(activeIndex(null)).toBeNull()
  })

  it('takes the initial preset from the setting, else the chart', () => {
    expect(initialPreset('chart', chart)).toBe('7d')
    expect(initialPreset('last15m', chart)).toBe('15m')
    expect(initialPreset('chart', null)).toBe('24h')
    expect(initialPreset('chart', { ...chart, defaultRange: 'bogus' })).toBe('24h')
  })

  it('falls back to a chart of the readable numeric members', () => {
    const plain = { ...sensorReading, trendCharts: undefined }
    expect(fallbackChart(plain)).toMatchObject({ members: ['Value', 'Quality'], splitBy: 'Metric', aggregate: 'avg' })
    expect(chartsOf(entity)).toEqual([chart])
    const hidden = { ...plain, members: plain.members.map((m) => (m.name === 'Value' || m.name === 'Quality' ? { ...m, canRead: false } : m)) }
    expect(chartsOf(hidden)).toEqual([])
  })

  it('formats the exact bucket range in the result time zone', () => {
    expect(bucketRangeText(T0, T0 + H, 'Europe/Istanbul', 'en-GB', false)).toBe('6 Dec, 03:00 – 04:00')
    expect(bucketRangeText(T0 - 3 * H, T0 + 21 * H, 'Europe/Istanbul', 'en-GB', true)).toBe('6 Dec 2026')
  })

  it('finds charts scoped to an entity in the trimmed meta', () => {
    const meta = { entities: [entity, { ...entity, id: 'Other', trendCharts: [{ ...chart, scope: null, scopeEntity: null }] }] } as unknown as MetaDocument
    expect(scopedCharts(meta, 'Telemetry.Device').map((x) => x.entity.id)).toEqual([sensorReading.id])
    expect(scopedCharts(meta, 'Inventory.Product')).toEqual([])
  })
})

describe('chart colors', () => {
  it('start with the theme primary color, skip neutrals and can be pinned with --keel-chart-N', () => {
    const teal = chartColors(mergeMantineTheme(DEFAULT_THEME, { primaryColor: 'teal' }), 3)
    expect(teal).toEqual([
      'var(--keel-chart-1, var(--mantine-color-teal-filled))',
      'var(--keel-chart-2, var(--mantine-color-orange-filled))',
      'var(--keel-chart-3, var(--mantine-color-grape-filled))',
    ])
    const brand = chartColors(mergeMantineTheme(DEFAULT_THEME, { primaryColor: 'brand', colors: { brand: DEFAULT_THEME.colors.blue } }), 2)
    expect(brand[0]).toBe('var(--keel-chart-1, var(--mantine-color-brand-filled))')
    expect(chartColors(DEFAULT_THEME, 20).every((c) => !c.includes('gray') && !c.includes('dark'))).toBe(true)
  })
})

describe('series client', () => {
  it('posts the request to /telemetry/{entity}/series', async () => {
    const fetch = vi.fn(async () => new Response(JSON.stringify(result), { status: 200, headers: { 'Content-Type': 'application/json' } }))
    const client = new KeelClient({ baseUrl: '/api', fetch })
    const body = { from: result.from, to: result.to, series: chartSpecs(chart), splitBy: 'Metric', timeZone: 'UTC' }
    expect(await client.series('Telemetry.SensorReading', body)).toEqual(result)
    const [url, init] = fetch.mock.calls[0] as unknown as [string, RequestInit]
    expect(url).toBe('/api/telemetry/Telemetry.SensorReading/series')
    expect(init.method).toBe('POST')
    expect(JSON.parse(init.body as string)).toEqual(body)
  })
})
