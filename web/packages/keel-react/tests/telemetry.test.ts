import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { KeelClient } from '../src/api/client'
import type { LiveSubscription } from '../src/dashboards/model/wire'
import { connectLive, parseHello } from '../src/live/connect'
import { parseTelemetryFrame, parseTelemetryGap, TelemetryStreams, type TelemetryEvent } from '../src/live/telemetry'

const sub = (key: string): LiveSubscription => ({ key, entity: 'Telemetry.SensorReading', fields: ['Value'], mode: 'last' })

/** A client whose PUT /live/subscriptions answers with `answer(items)` and records every body. */
const fakeClient = (answer: (keys: string[]) => { accepted: string[]; rejected: { key: string; reason: string }[] } = (keys) => ({ accepted: keys, rejected: [] })) => {
  const puts: { connection: string; items: LiveSubscription[] }[] = []
  const send = vi.fn(async (method: string, path: string, body?: unknown) => {
    expect([method, path]).toEqual(['PUT', '/live/subscriptions'])
    const b = body as { connection: string; items: LiveSubscription[] }
    puts.push(b)
    return new Response(JSON.stringify(answer(b.items.map((i) => i.key))))
  })
  return { client: { send } as unknown as KeelClient, puts }
}

describe('TelemetryStreams', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('PUTs the union of subscriptions once per debounce window, and again after unsubscribe', async () => {
    const { client, puts } = fakeClient()
    const streams = new TelemetryStreams(() => 1000)
    streams.attach(client)
    streams.setConnection('c1')
    const offA = streams.subscribe(sub('a'), () => {})
    streams.subscribe(sub('b'), () => {})
    streams.subscribe(sub('a'), () => {}) // shared key: one item
    await vi.advanceTimersByTimeAsync(150)
    expect(puts).toHaveLength(1)
    expect(puts[0]!.connection).toBe('c1')
    expect(puts[0]!.items.map((i) => i.key)).toEqual(['a', 'b'])
    offA()
    await vi.advanceTimersByTimeAsync(150)
    expect(puts).toHaveLength(1) // 'a' still has a subscriber
    expect(streams.keys).toEqual(['a', 'b'])
  })

  it('dispatches events by key and tells subscribers about rejections', async () => {
    const { client } = fakeClient((keys) => ({ accepted: keys.filter((k) => k !== 'bad'), rejected: [{ key: 'bad', reason: 'Field is not numeric.' }] }))
    const streams = new TelemetryStreams(() => 1000)
    streams.attach(client)
    streams.setConnection('c1')
    const good: TelemetryEvent[] = []
    const onRejected = vi.fn()
    const onAccepted = vi.fn()
    streams.subscribe(sub('good'), (e) => good.push(e), { onAccepted })
    streams.subscribe(sub('bad'), () => {}, { onRejected })
    await vi.advanceTimersByTimeAsync(150)
    expect(onAccepted).toHaveBeenCalledTimes(1)
    expect(onRejected).toHaveBeenCalledWith('Field is not numeric.')
    streams.dispatch({ type: 'telemetry', key: 'good', seq: 1, t: [5000], values: { Value: [1] } })
    streams.dispatch({ type: 'telemetry', key: 'other', seq: 1, t: [5000], values: { Value: [2] } })
    expect(good).toEqual([{ type: 'telemetry', key: 'good', seq: 1, t: [5000], values: { Value: [1] } }])
  })

  it('re-subscribes after a reconnect and emits a gap from the last received time; a server reset too', async () => {
    const { client, puts } = fakeClient()
    const streams = new TelemetryStreams(() => 1000)
    streams.attach(client)
    streams.setConnection('c1')
    const events: TelemetryEvent[] = []
    const onRejected = vi.fn()
    streams.subscribe(sub('k'), (e) => events.push(e), { onRejected })
    streams.subscribe(sub('quiet'), (e) => events.push(e))
    await vi.advanceTimersByTimeAsync(150)
    streams.dispatch({ type: 'telemetry', key: 'k', seq: 1, t: [7000], values: { Value: [1] } })
    events.length = 0

    streams.setConnection(null) // stream lost: values will not come meanwhile
    expect(onRejected).toHaveBeenCalledWith('unavailable')
    streams.setConnection('c2')
    expect(events).toEqual([{ type: 'gap', key: 'k', from: 7000 }, { type: 'gap', key: 'quiet', from: 1000 }])
    await vi.advanceTimersByTimeAsync(150)
    expect(puts.map((p) => p.connection)).toEqual(['c1', 'c2'])

    events.length = 0
    streams.reset()
    expect(events.map((e) => e.type)).toEqual(['gap', 'gap'])
  })

  it('marks every subscription unavailable when the PUT fails (connection on another node)', async () => {
    const send = vi.fn(async () => {
      throw new Error('404')
    })
    const streams = new TelemetryStreams(() => 1000)
    streams.attach({ send } as unknown as KeelClient)
    streams.setConnection('c1')
    const onRejected = vi.fn()
    streams.subscribe(sub('k'), () => {}, { onRejected })
    await vi.advanceTimersByTimeAsync(150)
    expect(onRejected).toHaveBeenCalledWith('unavailable')
  })
})

describe('telemetry wire parsing', () => {
  it('validates frames, gaps and hello', () => {
    expect(parseTelemetryFrame('{"key":"k","seq":2,"t":[1],"values":{"a":[1.5],"b":[null]}}')).toEqual({ type: 'telemetry', key: 'k', seq: 2, t: [1], values: { a: [1.5], b: [null] } })
    expect(parseTelemetryFrame('{"key":"k","seq":2,"t":[1],"values":{"a":["x"]}}')).toBeNull()
    expect(parseTelemetryFrame('{"key":"k","t":[1],"values":{}}')).toBeNull()
    expect(parseTelemetryFrame('nope')).toBeNull()
    expect(parseTelemetryGap('{"key":"k","from":12}')).toEqual({ type: 'gap', key: 'k', from: 12 })
    expect(parseTelemetryGap('{"key":"k"}')).toBeNull()
    expect(parseHello('{"heartbeat":25,"connection":"abc123"}')).toBe('abc123')
    expect(parseHello('{"heartbeat":25}')).toBeNull()
    expect(parseHello('{"connection":"<script>"}')).toBeNull()
  })

  it('connectLive forwards hello, telemetry and gap events', async () => {
    const body = [
      'event: hello\ndata: {"heartbeat":25,"connection":"c9"}\n\n',
      'event: telemetry\ndata: {"key":"k","seq":1,"t":[1],"values":{"Value":[3]}}\n\n',
      'event: gap\ndata: {"key":"k","from":5}\n\n',
    ].join('')
    const controller = new AbortController()
    const hellos: (string | null)[] = []
    const events: TelemetryEvent[] = []
    const client = {
      openEvents: vi.fn(async () => {
        if (hellos.length > 1) controller.abort()
        return new Response(body)
      }),
    } as unknown as KeelClient
    await connectLive(client, {
      signal: controller.signal,
      onEvent: () => {},
      onHello: (c) => hellos.push(c),
      onTelemetry: (e) => events.push(e),
      sleep: async () => {},
      random: () => 0.5,
    })
    expect(hellos.slice(0, 2)).toEqual(['c9', null])
    expect(events.slice(0, 2)).toEqual([
      { type: 'telemetry', key: 'k', seq: 1, t: [1], values: { Value: [3] } },
      { type: 'gap', key: 'k', from: 5 },
    ])
  })
})

describe('live consumers', () => {
  it('trend charts subscribe to their numeric fields, split and filter', async () => {
    const { trendLiveSubscription } = await import('../src/views/trend/useSeries')
    const s = trendLiveSubscription('T.R', { series: [{ field: 'Value', fn: 'avg' }, { field: 'Value', fn: 'max' }], splitBy: 'Metric', filter: null })!
    expect(s).toMatchObject({ entity: 'T.R', fields: ['Value'], splitBy: 'Metric', mode: 'last', maxHz: 1 })
    expect(s.filter).toBeUndefined()
    expect(trendLiveSubscription('T.R', { series: [{ field: '*', fn: 'count' }] })).toBeNull()
  })

  it('latest-value cells overlay newer live values of readable rows only', async () => {
    const { applyLatestFrame, mergeLatest } = await import('../src/views/series/LatestValues')
    const live = new Map()
    expect(applyLatestFrame(live, { type: 'telemetry', key: 'k', seq: 1, t: [Date.parse('2026-12-07T10:00:05Z')], values: { 'Temperature|m1': [21], 'Temperature|m9': [99] } })).toBe(true)
    const polled = new Map([['m1', { Temperature: { value: 20, time: '2026-12-07T10:00:00Z' }, Power: null }]])
    const merged = mergeLatest(polled, live)
    expect(merged.get('m1')).toEqual({ Temperature: { value: 21, time: '2026-12-07T10:00:05.000Z' }, Power: null })
    expect(merged.has('m9')).toBe(false)
    const older = mergeLatest(new Map([['m1', { Temperature: { value: 30, time: '2026-12-07T10:01:00Z' } }]]), live)
    expect(older.get('m1')!.Temperature!.value).toBe(30)
  })
})
