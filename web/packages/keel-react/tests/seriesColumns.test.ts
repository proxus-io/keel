import { afterEach, describe, expect, it, vi } from 'vitest'
import type { SeriesMeta } from '../src/api/seriesTypes'
import type { EntityMeta } from '../src/api/types'
import { listColumns } from '../src/model'
import { exportRequest } from '../src/views/list/exportRequest'
import { allowedAggregates, effectiveTotals, emptyLayout } from '../src/views/list/gridLayout'
import { applyState } from '../src/views/list/variants'
import { chunkIds, createLatestHub, latestByObject, latestCellState } from '../src/views/series/latestColumns'
import { product } from './fixtures'

const temperature: SeriesMeta = {
  name: 'Temperature', caption: 'Temperature', unit: '°C', interpolation: 'linear', aggregate: 'avg', defaultRange: '24h', source: 'Demo.MachineSignal',
}
const power: SeriesMeta = { ...temperature, name: 'Power', caption: 'Power', unit: 'kW' }
const rollup: SeriesMeta = { ...temperature, name: 'AvgTemperature', caption: 'Average', rollup: { relation: 'machines', entityId: 'X', series: 'Temperature' } }
const machine: EntityMeta = {
  ...product,
  series: [temperature, power, rollup],
  listView: { id: 'Demo.Machine.ListView', columns: ['Name', 'Temperature', 'Power', 'AvgTemperature'], hiddenColumns: ['Power'], widths: { Temperature: 130 } },
}

describe('latest-value list columns', () => {
  afterEach(() => vi.useRealTimers())

  it('turns bound series of the view into read-only columns without query features; rollups and unknown names are skipped', () => {
    const columns = listColumns(machine)
    expect(columns.map((c) => c.id)).toEqual(['Name', 'Temperature', 'Power'])
    const t = columns[1]!
    expect(t).toMatchObject({ field: 'Temperature', caption: 'Temperature', dataType: 'double', width: 130, sortable: false, filterable: false, groupable: false })
    expect(t.series?.name).toBe('Temperature')
    expect(t.member.unit).toBe('°C')
    expect(columns[2]!.initiallyHidden).toBe(true)
  })

  it('is never exported, totalled or restored as a sort or total from a variant', () => {
    const columns = listColumns(machine)
    expect(exportRequest(columns, {}, null, [])?.select).toEqual(['Name'])
    const t = columns.find((c) => c.id === 'Temperature')!
    expect(allowedAggregates(t)).toEqual([])
    expect(effectiveTotals(columns, { ...emptyLayout(), totals: { Temperature: 'count' } })).toEqual({})
    const state = applyState({ v: 1, sort: [{ field: 'Temperature' }], totals: [{ field: 'Temperature', fn: 'avg' }],
      columns: [{ id: 'Temperature', visible: false, width: 150 }] }, columns, {})
    // Sort is ignored by the grid (the column is not sortable); visibility and width persist like any column.
    expect(state.visibility.Temperature).toBe(false)
    expect(state.layout?.sizing.Temperature).toBe(150)
    expect(state.layout?.totals).toEqual({})
  })

  it('collects the rendered cells into one coalesced, stable request set', () => {
    vi.useFakeTimers()
    const hub = createLatestHub(50)
    const listener = vi.fn()
    hub.subscribe(listener)
    const a = hub.register('b', 'Temperature')
    const b = hub.register('a', 'Temperature')
    const c = hub.register('a', 'Power')
    expect(hub.snapshot()).toEqual({ ids: [], series: [] })
    vi.advanceTimersByTime(50)
    expect(listener).toHaveBeenCalledTimes(1)
    const first = hub.snapshot()
    expect(first).toEqual({ ids: ['a', 'b'], series: ['Power', 'Temperature'] })
    // Re-registering the same cell (scrolling back) keeps the snapshot and does not notify.
    a()
    const again = hub.register('b', 'Temperature')
    vi.advanceTimersByTime(50)
    expect(hub.snapshot()).toBe(first)
    expect(listener).toHaveBeenCalledTimes(1)
    again()
    b()
    c()
    c() // idempotent
    vi.advanceTimersByTime(50)
    expect(hub.snapshot()).toEqual({ ids: [], series: [] })
    expect(listener).toHaveBeenCalledTimes(2)
  })

  it('chunks ids to the server limit and maps the answer by object', () => {
    const ids = Array.from({ length: 450 }, (_, i) => `id${i}`)
    expect(chunkIds(ids).map((c) => c.length)).toEqual([200, 200, 50])
    const map = latestByObject([{ items: [{ id: 'a', values: { Temperature: { value: 21.5, time: '2026-12-07T10:00:00Z' } } }] }, undefined])
    expect(map.get('a')?.Temperature?.value).toBe(21.5)
    expect(map.has('b')).toBe(false)
  })

  it('shows loading, none (no reading or unreadable alike), fresh and stale values', () => {
    const readAt = Date.parse('2026-12-07T10:10:00Z')
    const values = { Temperature: { value: 21.5, time: '2026-12-07T10:00:00Z' }, Power: null }
    expect(latestCellState(values, 'Temperature', false, readAt, 300_000)).toEqual({ kind: 'loading' })
    expect(latestCellState(undefined, 'Temperature', true, readAt, 300_000)).toEqual({ kind: 'none' })
    expect(latestCellState(values, 'Power', true, readAt, 300_000)).toEqual({ kind: 'none' })
    expect(latestCellState(values, 'Temperature', true, readAt, 900_000)).toMatchObject({ kind: 'value', value: 21.5, stale: false })
    expect(latestCellState(values, 'Temperature', true, readAt, 300_000)).toMatchObject({ kind: 'value', stale: true })
    expect(latestCellState({ Temperature: { value: 1, time: 'garbage' } }, 'Temperature', true, readAt, 300_000)).toMatchObject({ stale: true })
  })
})
