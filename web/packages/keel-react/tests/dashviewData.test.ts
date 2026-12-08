import { describe, expect, it, vi } from 'vitest'
import { QueryClient } from '@tanstack/react-query'
import { createQueryBatcher, chunkWidgets } from '../src/dashboards/data/batcher'
import { alignSeries, frameToCsv, reduceValues, stackColumns, timeFieldOf, timeSeriesOf, valueItems, visibleResults, type OkResult } from '../src/dashboards/data/frames'
import { flushFrames } from '../src/dashboards/data/frameScheduler'
import { LiveFeed, liveSubscriptionOf, mergeLiveResults, substituteParams } from '../src/dashboards/data/live'
import { liveKeyOf, LiveBuffer, mergeLive } from '../src/dashboards/data/liveBuffer'
import { isDashboardDataKey, widgetItems, widgetQueryKey, withCrossFilter } from '../src/dashboards/data/requests'
import { applyInvalidation, planInvalidation } from '../src/live/invalidate'
import type { DashboardQueryRequest, DataFrame, QueryResult } from '../src/dashboards/model/wire'

const tsFrame = (times: number[], cols: Record<string, (number | null)[]>, extra: Partial<DataFrame> = {}): DataFrame => ({
  fields: [{ name: 'time', type: 'time', values: times }, ...Object.entries(cols).map(([name, values]) => ({ name, type: 'number' as const, values }))],
  ...extra,
})
const ok = (ref: string, frame: DataFrame, widget = 'w'): OkResult => ({ widget, ref, status: 'ok', frame })

describe('frame shaping', () => {
  it('extracts numeric series of time frames and aligns them on the union of times', () => {
    const a = ok('A', tsFrame([1000, 2000, 3000], { 'Avg(Temp)': [1, 2, 3] }))
    const b = ok('B', tsFrame([2000, 4000], { 'Avg(Load)': [10, 40] }))
    const series = timeSeriesOf([a, b])
    expect(series.map((s) => s.key)).toEqual(['A/Avg(Temp)', 'B/Avg(Load)'])
    expect(alignSeries(series)).toEqual({ x: [1000, 2000, 3000, 4000], ys: [[1, 2, 3, null], [null, 10, null, 40]] })
    expect(stackColumns([[1, null, 2], [3, 4, null]])).toEqual([[1, null, 2], [4, 4, 2]])
  })

  it('treats latest frames ("<series>.time" columns) as row frames, not time series', () => {
    const latest: DataFrame = { fields: [
      { name: 'id', type: 'id', entity: 'Demo.Machine', values: ['m1', 'm2'] },
      { name: 'Temp', type: 'number', values: [21, 23] },
      { name: 'Temp.time', type: 'time', values: [1, 2] },
    ] }
    expect(timeFieldOf(latest)).toBeUndefined()
    expect(valueItems([ok('A', latest)]).map((i) => [i.label, i.value])).toEqual([['m1', 21], ['m2', 23]])
  })

  it('reduces columns', () => {
    const v = [null, 4, 2, 9, null]
    expect([reduceValues(v, 'last'), reduceValues(v, 'first'), reduceValues(v, 'min'), reduceValues(v, 'max'), reduceValues(v, 'mean'), reduceValues(v, 'count'), reduceValues(v, 'delta')])
      .toEqual([9, 4, 2, 9, 5, 3, 5])
    expect(reduceValues([null], 'last')).toBeNull()
  })

  it('labels group rows by their key and hides hidden queries', () => {
    const groups: DataFrame = { fields: [
      { name: 'Line', type: 'string', entity: 'Demo.Order', member: 'Line', values: ['L1', 'L2'] },
      { name: 'count', type: 'number', values: [5, 7] },
    ] }
    const items = valueItems([ok('A', groups)])
    expect(items.map((i) => [i.label, i.value, i.id])).toEqual([['L1', 5, 'L1'], ['L2', 7, 'L2']])
    const widget = { type: 'stat' as const, queries: [{ ref: 'A', source: 'entity' as const, entity: 'E' }, { ref: 'B', source: 'entity' as const, entity: 'E', hidden: true }] }
    expect(visibleResults(widget, [ok('A', groups), ok('B', groups)]).map((r) => r.ref)).toEqual(['A'])
  })

  it('writes CSV with ISO times, quoting and formula neutralisation', () => {
    const frame: DataFrame = { fields: [
      { name: 'time', type: 'time', values: [Date.UTC(2026, 11, 7)] },
      { name: 'Name', type: 'string', caption: 'Machine, name', values: ['=HYPERLINK("x")'] },
      { name: 'Value', type: 'number', values: [-3] },
    ] }
    expect(frameToCsv(frame)).toBe('time,"Machine, name",Value\r\n2026-12-07T00:00:00.000Z,"\'=HYPERLINK(""x"")",-3')
  })
})

describe('live ring buffer', () => {
  it('feeds Max / Min series from the window extremes, other series from the last value', () => {
    const keys = ['Value', 'Value.min', 'Value.max', 'Value|m1', 'Value|m1.max']
    expect(liveKeyOf({ name: 'Max(Value)', type: 'number', member: 'Value', values: [] }, keys)).toBe('Value.max')
    expect(liveKeyOf({ name: 'Min(Value)', type: 'number', member: 'Value', values: [] }, keys)).toBe('Value.min')
    expect(liveKeyOf({ name: 'Max(Value)', type: 'number', member: 'Value', series: 'm1', values: [] }, keys)).toBe('Value|m1.max')
    expect(liveKeyOf({ name: 'Avg(Value)', type: 'number', member: 'Value', values: [] }, keys)).toBe('Value')
    expect(liveKeyOf({ name: 'Max(Value)', type: 'number', member: 'Value', values: [] }, ['Value'])).toBe('Value')
  })

  it('appends newer points, drops replays and duplicates by sequence, and trims to capacity', () => {
    const b = new LiveBuffer(4)
    expect(b.append([1, 2], { v: [1, 2] }, 1)).toBe(2)
    expect(b.append([2, 3], { v: [2, 3] }, 1)).toBe(0) // same seq
    expect(b.append([2, 3], { v: [2, 3], 'v.max': [5, 6] }, 2)).toBe(1) // t=2 already there
    expect(b.since(1)).toEqual({ t: [2, 3], values: new Map([['v', [2, 3]], ['v.max', [null, 6]]]) })
    b.append([4, 5, 6], { v: [4, 5, 6] }, 3)
    expect(b.length).toBe(4)
    b.trimBefore(5)
    expect(b.since(-Infinity).t).toEqual([5, 6])
  })

  it('merges live points behind the history and slides the window', () => {
    const b = new LiveBuffer()
    b.append([3000, 4000, 5000], { Temp: [3, 4, 5], 'Temp|M2': [30, 40, 50] })
    const frame: DataFrame = { fields: [
      { name: 'time', type: 'time', values: [1000, 2000, 3000] },
      { name: 'Avg(Temp)', type: 'number', member: 'Temp', values: [1, 2, 3] },
      { name: 'Avg(Temp) M2', type: 'number', member: 'Temp', series: 'M2', values: [10, 20, 30] },
    ] }
    const merged = mergeLive(frame, b)
    expect(merged.fields.map((f) => f.values)).toEqual([[1000, 2000, 3000, 4000, 5000], [1, 2, 3, 4, 5], [10, 20, 30, 40, 50]])
    expect(mergeLive(frame, b, 2500).fields[0]!.values).toEqual([3000, 4000, 5000])
  })

  it('applies stream events once per animation frame and asks for history on gaps', () => {
    const feed = new LiveFeed()
    const listener = vi.fn()
    feed.subscribe(listener)
    expect(feed.apply('A', { type: 'telemetry', key: 'w.A', seq: 1, t: [1], values: { v: [1] } })).toBe(false)
    feed.apply('A', { type: 'telemetry', key: 'w.A', seq: 2, t: [2], values: { v: [2] } })
    expect(listener).not.toHaveBeenCalled()
    flushFrames()
    expect(listener).toHaveBeenCalledTimes(1)
    expect(feed.version()).toBe(1)
    expect(feed.apply('A', { type: 'gap', key: 'w.A', from: 2 })).toBe(true)
    const results: QueryResult[] = [ok('A', tsFrame([0], { v: [0] }))]
    const merged = mergeLiveResults(results, feed, undefined, feed.version())
    expect(merged?.[0]?.status === 'ok' && merged[0].frame.fields[1]!.values).toEqual([0, 1, 2])
  })

  it('updates latest-value rows with the newest live value per object', () => {
    const feed = new LiveFeed()
    feed.apply('A', { type: 'telemetry', key: 'w.A', seq: 1, t: [5], values: { 'Temp|m2': [99] } })
    const latest: DataFrame = { fields: [{ name: 'id', type: 'id', values: ['m1', 'm2'] }, { name: 'Temp', type: 'number', values: [21, 23] }] }
    const merged = mergeLiveResults([ok('A', latest)], feed, undefined, 1)
    expect(merged?.[0]?.status === 'ok' && merged[0].frame.fields[1]!.values).toEqual([21, 99])
  })

  it('builds stream subscriptions from live queries (frame key, variables substituted)', () => {
    const q = { ref: 'A', source: 'telemetry' as const, entity: 'Demo.Signal', filter: { field: 'Machine', op: 'in', param: 'machine' }, series: [{ field: 'Value', fn: 'avg' as const }], splitBy: 'Machine', live: { mode: 'window' as const, maxHz: 2 } }
    expect(liveSubscriptionOf('w1', q, { fields: [], live: 'w1.A' }, { machine: ['m1', 'm2'] })).toEqual({
      key: 'w1.A', mode: 'window', maxHz: 2, entity: 'Demo.Signal', filter: { field: 'Machine', op: 'in', values: ['m1', 'm2'] }, fields: ['Value'], splitBy: 'Machine',
    })
    expect(substituteParams({ and: [{ field: 'X', op: 'eq', param: 'v' }] }, { v: ['$__all'] })).toEqual({ and: [{ const: true }] })
    expect(liveSubscriptionOf('w1', { ...q, live: undefined }, undefined, {})).toBeNull()
  })
})

describe('query batching', () => {
  const response = (request: DashboardQueryRequest) => ({
    time: { from: 'a', to: 'b', zone: 'UTC' },
    results: request.queries.map((q) => ({ widget: q.widget, ref: q.query.ref, status: 'ok' as const, frame: { fields: [] } })),
  })
  const query = (ref = 'A') => ({ ref, source: 'entity' as const, entity: 'E' })

  it('sends the widgets of one window in one request and hands each widget its results', async () => {
    const send = vi.fn(async (r: DashboardQueryRequest) => response(r))
    const batcher = createQueryBatcher(send, { delayMs: 1000 })
    const ctx = { time: { from: 'now-6h' } }
    const a = batcher.enqueue(ctx, [{ widget: 'w1', query: query('A') }, { widget: 'w1', query: query('B') }])
    const b = batcher.enqueue(ctx, [{ widget: 'w2', query: query('A') }])
    const c = batcher.enqueue({ time: { from: 'today' } }, [{ widget: 'w3', query: query() }])
    batcher.flush()
    expect(send).toHaveBeenCalledTimes(2)
    expect(send.mock.calls[0]![0].queries.map((q) => q.widget)).toEqual(['w1', 'w1', 'w2'])
    expect((await a).results.map((r) => `${r.widget}:${r.ref}`)).toEqual(['w1:A', 'w1:B'])
    expect((await b).results.map((r) => r.widget)).toEqual(['w2'])
    expect((await c).results.map((r) => r.widget)).toEqual(['w3'])
  })

  it('splits at 64 queries without splitting a widget, and drops aborted widgets', async () => {
    expect(chunkWidgets([{ items: new Array(40) }, { items: new Array(30) }, { items: new Array(20) }, { items: new Array(70) }]).map((c) => c.length)).toEqual([1, 2, 1])
    const send = vi.fn(async (r: DashboardQueryRequest) => response(r))
    const batcher = createQueryBatcher(send, { delayMs: 1000 })
    const controller = new AbortController()
    const gone = batcher.enqueue({ time: { from: 'x' } }, [{ widget: 'w1', query: query() }], controller.signal)
    const kept = batcher.enqueue({ time: { from: 'x' } }, [{ widget: 'w2', query: query() }])
    controller.abort()
    batcher.flush()
    await expect(gone).rejects.toThrow()
    expect((await kept).results).toHaveLength(1)
    expect(send.mock.calls[0]![0].queries.map((q) => q.widget)).toEqual(['w2'])
  })

  it('ANDs the cross-filter into entity queries over the same entity (not the source widget)', () => {
    const filter = { entity: 'E', field: 'Line', value: 'L1', source: 'w9' }
    expect(withCrossFilter({ ...query(), filter: { field: 'X', op: 'eq', value: 1 } }, filter, 'w1')).toMatchObject({
      filter: { and: [{ field: 'X', op: 'eq', value: 1 }, { field: 'Line', op: 'eq', value: 'L1' }] },
    })
    expect(withCrossFilter(query(), filter, 'w9')).toEqual(query())
    expect(widgetItems('w1', { type: 'bar', queries: [query()] }, 333, null)[0]!.width).toBe(350)
  })

  it('keys entity widgets under the entity so live change events refetch them', async () => {
    const client = new QueryClient()
    const items = widgetItems('w1', { type: 'stat', queries: [query()] }, 300, null)
    const key = widgetQueryKey({ time: { from: 'now-1h' } }, items)
    expect(isDashboardDataKey(key)).toBe(true)
    client.setQueryData(key, { results: [] })
    await applyInvalidation(client, planInvalidation([{ type: 'change', change: { entity: 'E', op: 'update', ids: ['1'], versions: ['v'], self: false } }], undefined, () => null, () => false))
    expect(client.getQueryState(key)?.isInvalidated).toBe(true)
  })
})
