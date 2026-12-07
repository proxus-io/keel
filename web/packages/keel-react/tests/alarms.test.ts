import { describe, expect, it } from 'vitest'
import {
  alarmQueryString,
  alarmWindow,
  badgeText,
  parseLiveAlarm,
  severityColor,
  shouldToast,
  stateColor,
  type LiveAlarm,
} from '../src/alarms/alarmModel'
import type { MetaDocument } from '../src/api/types'
import { builtInCommands } from '../src/shell/palette/paletteCommands'
import { paths } from '../src/shell/paths'
import { product } from './fixtures'

const ID = '0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b'

describe('alarm stream events', () => {
  it('accepts the two shapes the server sends', () => {
    expect(parseLiveAlarm(JSON.stringify({ op: 'raise', id: ID, severity: 'critical', self: false }))).toEqual({
      op: 'raise', id: ID, severity: 'critical', self: false,
    })
    expect(parseLiveAlarm('{"op":"change","id":null,"severity":null,"self":false}')).toEqual({ op: 'change', id: null, severity: null, self: false })
  })

  it('rejects malformed or inconsistent payloads', () => {
    for (const bad of [
      'nonsense',
      '{}',
      '{"op":"explode","id":null,"severity":null,"self":false}',
      `{"op":"raise","id":"${ID}","severity":"fatal","self":false}`,
      `{"op":"raise","id":"${ID}","severity":"critical"}`,
      '{"op":"raise","id":null,"severity":"critical","self":false}',
      `{"op":"change","id":"${ID}","severity":null,"self":false}`,
      `{"op":"raise","id":"${'x'.repeat(65)}","severity":"info","self":false}`,
      '{"op":"raise","id":"","severity":"info","self":false}',
    ])
      expect(parseLiveAlarm(bad)).toBeNull()
  })

  it('toasts only new critical alarms of others, unless muted', () => {
    const raise: LiveAlarm = { op: 'raise', id: ID, severity: 'critical', self: false }
    expect(shouldToast(raise, false)).toBe(true)
    expect(shouldToast({ ...raise, op: 'reraise' }, false)).toBe(true)
    expect(shouldToast(raise, true)).toBe(false)
    expect(shouldToast({ ...raise, self: true }, false)).toBe(false)
    expect(shouldToast({ ...raise, severity: 'warning' }, false)).toBe(false)
    expect(shouldToast({ ...raise, op: 'ack' }, false)).toBe(false)
    expect(shouldToast({ op: 'change', id: null, severity: null, self: false }, false)).toBe(false)
  })
})

describe('alarm presentation', () => {
  it('caps the bell badge and hides it when nothing is unread', () => {
    expect(badgeText(undefined)).toBeNull()
    expect(badgeText({ unread: 0 })).toBeNull()
    expect(badgeText({ unread: 7 })).toBe('7')
    expect(badgeText({ unread: 100 })).toBe('99+')
  })

  it('maps severities and states to theme colors', () => {
    expect(['critical', 'warning', 'info'].map((s) => severityColor(s as 'info'))).toEqual(['red', 'orange', 'blue'])
    expect(['active', 'acknowledged', 'cleared', 'closed'].map((s) => stateColor(s as 'active'))).toEqual(['red', 'yellow', 'teal', 'gray'])
  })

  it('frames the trend chart around the alarm', () => {
    const hour = 3_600_000
    const raised = Date.parse('2026-12-01T10:00:30Z')
    const cleared = Date.parse('2026-12-01T14:00:00Z')
    const now = Date.parse('2026-12-06T00:00:00Z')
    expect(alarmWindow({ raisedAt: '2026-12-01T10:00:30Z', clearedAt: '2026-12-01T14:00:00Z' }, now)).toEqual({
      preset: null, from: raised - 30_000 - hour, to: cleared + hour,
    })
    // Still active: until now, but at least two hours wide (capped at now).
    const open = alarmWindow({ raisedAt: '2026-12-05T23:30:00Z', clearedAt: null }, now)
    expect(open.to).toBe(now)
    expect(open.from).toBe(now - 30 * 60_000 - hour)
  })
})

describe('alarm requests', () => {
  it('builds the query string of the list', () => {
    expect(alarmQueryString({})).toBe('')
    expect(alarmQueryString({ states: ['open', 'open'], severities: ['critical'], rules: ['A.B.C'], scopeEntity: 'Demo.Asset', scope: ID, shelved: false, take: 50 }, 'c1'))
      .toBe(`?state=open&severity=critical&rule=A.B.C&scopeEntity=Demo.Asset&scope=${ID}&shelved=false&take=50&cursor=c1`)
    expect(alarmQueryString({ shelved: null })).toBe('')
  })

  it('links the console with presets', () => {
    expect(paths.alarms()).toBe('/_keel/alarms')
    expect(paths.alarms({ alarm: ID })).toBe(`/_keel/alarms?alarm=${ID}`)
    expect(paths.alarms({ severity: 'critical', state: 'open' })).toBe('/_keel/alarms?severity=critical&state=open')
  })
})

describe('alarm palette commands', () => {
  const meta: MetaDocument = { roles: [], administrative: false, navigation: [], entities: [product] }

  it('offers the console only when meta carries alarm rules', () => {
    expect(builtInCommands(meta, [], () => {}).some((c) => c.id.startsWith('go:_keel.alarms'))).toBe(false)
    const visited: string[] = []
    const withAlarms: MetaDocument = { ...meta, alarms: { canHandle: false, rules: [] } }
    const commands = builtInCommands(withAlarms, [], (to) => visited.push(to)).filter((c) => c.id.startsWith('go:_keel.alarms'))
    expect(commands.map((c) => c.id)).toEqual(['go:_keel.alarms', 'go:_keel.alarms.critical'])
    for (const c of commands) c.run()
    expect(visited).toEqual(['/_keel/alarms', '/_keel/alarms?severity=critical&state=open'])
  })
})
