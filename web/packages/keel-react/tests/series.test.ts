import { describe, expect, it, vi } from 'vitest'
import { KeelClient } from '../src/api/client'
import { boundSeries, fetchLatestSeries, fetchObjectSeries, type ObjectSeriesResult, type SeriesMeta } from '../src/api/seriesTypes'
import type { EntityMeta } from '../src/api/types'
import { en } from '../src/i18n/messages.en'
import { tr } from '../src/i18n/messages.tr'
import { chartSpecs, shapeTrend } from '../src/views/trend/trendModel'
import { formatSeriesValue, lastBucket, seriesChart, seriesEntity, seriesValues, sparkPath } from '../src/views/series/seriesModel'
import { product } from './fixtures'

const temperature: SeriesMeta = {
  name: 'Temperature', caption: 'Temperature', unit: '°C', interpolation: 'linear', aggregate: 'avg', defaultRange: '24h', source: 'Demo.MachineSignal',
}
const power: SeriesMeta = { ...temperature, name: 'Power', caption: 'Power', unit: 'kW', interpolation: 'step', aggregate: 'max' }
const rollup: SeriesMeta = {
  name: 'AvgTemperature', caption: 'Average', unit: '°C', interpolation: 'linear', aggregate: 'avg', defaultRange: '24h',
  rollup: { relation: 'machines', entityId: 'Demo.Machine', series: 'Temperature' },
}
const machine: EntityMeta = { ...product, id: 'Demo.Machine', series: [temperature, power, rollup] }

const H = 3_600_000
const T0 = Date.UTC(2026, 11, 7, 0)
const result: ObjectSeriesResult = {
  bucket: '1h', bucketMs: H, calendar: false, timeZone: 'UTC', from: new Date(T0).toISOString(), to: new Date(T0 + 3 * H).toISOString(),
  times: [T0, T0 + H, T0 + 2 * H], splitBy: null, truncated: false,
  series: [{ count: [2, 0, 1], values: { 'Avg(Temperature)': [20, null, 22], 'Min(Temperature)': [19, null, 22], 'Max(Temperature)': [21, null, 22], 'Max(Power)': [5, null, null] } }],
  rollups: [],
}
const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } })

describe('time-series properties', () => {
  it('describes each series to the trend components as a readable double member with its unit', () => {
    const synthetic = seriesEntity(machine, machine.series ?? [])
    expect(synthetic.members.map((m) => [m.name, m.dataType, m.unit, m.canRead])).toEqual([
      ['Temperature', 'double', '°C', true], ['Power', 'double', 'kW', true], ['AvgTemperature', 'double', '°C', true],
    ])
    expect(seriesChart(power)).toMatchObject({ members: ['Power'], aggregate: 'max', envelope: false, splitBy: null, interpolation: 'step' })
    expect(chartSpecs(seriesChart(temperature))).toEqual([
      { field: 'Temperature', fn: 'avg' }, { field: 'Temperature', fn: 'min' }, { field: 'Temperature', fn: 'max' },
    ])
    const shaped = shapeTrend(result, seriesChart(temperature), synthetic)
    expect(shaped.lines.map((l) => [l.member, l.unit])).toEqual([['Temperature', '°C']])
  })

  it('reads values in the default aggregation, the newest non-empty bucket and formats with units', () => {
    expect(seriesValues(result, temperature)).toEqual([20, null, 22])
    expect(seriesValues(result, power)).toEqual([5, null, null])
    expect(seriesValues(undefined, power)).toEqual([])
    expect(lastBucket(result, temperature)).toEqual({ value: 22, time: T0 + 2 * H })
    expect(lastBucket(result, power)).toEqual({ value: 5, time: T0 })
    expect(lastBucket(result, rollup)).toBeNull()
    expect(formatSeriesValue(null, '°C')).toBe('—')
    expect(formatSeriesValue(21.5, '°C')).toMatch(/^21[.,]5\d? °C$/)
    expect(formatSeriesValue(3, null)).not.toContain(' ')
  })

  it('draws sparklines with open gaps and steps', () => {
    expect(sparkPath([], 100, 20)).toBe('')
    expect(sparkPath([null, null], 100, 20)).toBe('')
    const gap = sparkPath([1, 2, null, 3], 90, 20)
    expect(gap.match(/M/g)).toHaveLength(2)
    expect(sparkPath([1, 2], 100, 20, true)).toMatch(/^M0\.0 19\.0H100\.0V1\.0$/)
    expect(sparkPath([5, 5, 5], 100, 20)).not.toContain('NaN')
  })

  it('offers only bound series to /series/latest', () => {
    expect(boundSeries(machine.series).map((s) => s.name)).toEqual(['Temperature', 'Power'])
    expect(boundSeries(undefined)).toEqual([])
  })

  it('posts object series and latest requests', async () => {
    const fetch = vi.fn(async () => json(result))
    const client = new KeelClient({ baseUrl: '/api', fetch })
    const body = { from: result.from, to: result.to, series: [{ field: 'Temperature', fn: 'avg' as const }] }
    expect(await fetchObjectSeries(client, 'Demo.Machine', 'a/b', body)).toEqual(result)
    const [url, init] = fetch.mock.calls[0] as unknown as [string, RequestInit]
    expect(url).toBe('/api/data/Demo.Machine/a%2Fb/series/query')
    expect(init.method).toBe('POST')
    expect(JSON.parse(init.body as string)).toEqual(body)

    const latest = { items: [{ id: 'x', values: { Temperature: { value: 21, time: '2026-12-07T00:00:00Z' }, Power: null } }] }
    const fetch2 = vi.fn(async () => json(latest))
    const client2 = new KeelClient({ baseUrl: '/api', fetch: fetch2 })
    expect(await fetchLatestSeries(client2, { entity: 'Demo.Machine', ids: ['x'], within: '24h' })).toEqual(latest)
    expect((fetch2.mock.calls[0] as unknown as [string])[0]).toBe('/api/series/latest')
  })

  it('has every series text in English and Turkish', () => {
    const keys = Object.keys(en).filter((k) => k.startsWith('series.'))
    expect(keys.length).toBeGreaterThan(5)
    for (const k of keys) expect((tr as Record<string, string>)[k], k).toBeTruthy()
  })
})
