import { afterEach, describe, expect, it, vi } from 'vitest'
import type { BusinessTime } from '../src/api/calendarTypes'
import { evaluate } from '../src/api/evaluate'
import { periodDays, periodInstants } from '../src/api/periods'
import type { DashboardMeta } from '../src/api/dashboardTypes'
import type { EntityMeta, MemberMeta, MetaDocument } from '../src/api/types'
import { businessTimeText, formatAlarmTime, sameZoneRules, zoneSuffix } from '../src/calendar/siteTime'
import { setI18n } from '../src/i18n/i18n'
import { memberSchema } from '../src/schema/metaZod'
import { kpiRequests, withZoneMode } from '../src/views/dashboard/dashboardModel'
import { compileFilter, filterFields, type FilterGroup } from '../src/views/list/filterBuilder/filterTree'
import { criteriaToFilter } from '../src/views/list/filterBuilder/fromCriteria'
import {
  bucketChoices, bucketLabel, dashboardHasBusinessZone, displayZone, readZoneMode, seriesZone, writeZoneMode,
} from '../src/views/trend/zoneMode'
import { product, sensorReading } from './fixtures'

afterEach(() => {
  setI18n({ timeZone: null, locale: 'en', formatLocale: null })
  vi.unstubAllGlobals()
})

const berlin = { path: 'Line.TimeZone', zoneEntity: 'Demo.Facility', zoneMember: 'TimeZone', source: 'containment' as const, calendar: true }
const plantProduct: EntityMeta = { ...product, businessZone: berlin }
const plantSignal: EntityMeta = { ...sensorReading, businessZone: { ...berlin, source: 'scope', scope: { member: 'MachineId', entity: 'Demo.Machine' } } }

/** A Map-backed localStorage (the test environment is node). */
const stubStorage = () => {
  const map = new Map<string, string>()
  vi.stubGlobal('localStorage', { getItem: (k: string) => map.get(k) ?? null, setItem: (k: string, v: string) => void map.set(k, v) })
  return map
}

describe('zone mode switch: state and requests', () => {
  it('defaults to plant time, remembers the choice per view and ignores junk', () => {
    const map = stubStorage()
    expect(readZoneMode('dashboard:Demo.PlantTime')).toBe('business')
    writeZoneMode('dashboard:Demo.PlantTime', 'utc')
    expect(readZoneMode('dashboard:Demo.PlantTime')).toBe('utc')
    expect(readZoneMode('trend:Demo.MachineSignal')).toBe('business')
    map.set('keel.zoneMode.trend:X', 'mars')
    expect(readZoneMode('trend:X')).toBe('business')
  })

  it('works without storage', () => {
    vi.stubGlobal('localStorage', undefined)
    writeZoneMode('x', 'viewer')
    expect(readZoneMode('x')).toBe('business')
  })

  it('sends zoneMode (never a pinned timeZone) for entities with a business zone; others keep the viewer zone', () => {
    expect(seriesZone(plantSignal, 'utc', 'Asia/Tokyo')).toEqual({ zoneMode: 'utc' })
    expect(seriesZone(plantSignal, 'business', 'Asia/Tokyo')).toEqual({ zoneMode: 'business' })
    expect(seriesZone(sensorReading, 'utc', 'Asia/Tokyo')).toEqual({ timeZone: 'Asia/Tokyo' })
  })

  it('adds the mode to KPI, chart and list requests; a pinned comparison zone stays', () => {
    const kpi = { id: 'K', kind: 'kpi' as const, caption: 'K', span: 3, entity: product.id, aggregate: 'count' as const }
    const { current, previous } = kpiRequests(plantProduct, { ...kpi, filter: { field: 'UpdatedAt', op: 'inPeriod', period: 'productionDay' } }, 0, 'UTC', 'business')
    expect(current).toMatchObject({ zoneMode: 'business', filter: { period: 'productionDay' } })
    expect(previous).toBeNull()
    const pinned = kpiRequests(plantProduct, { ...kpi, compare: { member: 'UpdatedAt', period: 'day', timeZone: 'Europe/Istanbul' } }, 0, 'UTC', 'viewer')
    expect(pinned.current).toMatchObject({ zoneMode: 'viewer', timeZone: 'Europe/Istanbul' })
    expect(pinned.previous).toMatchObject({ zoneMode: 'viewer' })
    expect(withZoneMode({ take: 5 }, undefined)).toEqual({ take: 5 })
    expect(withZoneMode({ take: 5 }, 'utc')).toEqual({ take: 5, zoneMode: 'utc' })
  })

  it('shows the switch only on dashboards reading an entity with a business zone', () => {
    const meta = { entities: [plantProduct, sensorReading] } as unknown as MetaDocument
    const dash = (entity: string): DashboardMeta => ({
      id: 'D', caption: 'D', order: 0, refreshSeconds: 0,
      widgets: [{ id: 'T', kind: 'text', caption: '', span: 12, markdown: '' }, { id: 'W', kind: 'list', caption: '', span: 6, entity, take: 5 }],
    })
    expect(dashboardHasBusinessZone(dash(plantProduct.id), meta)).toBe(true)
    expect(dashboardHasBusinessZone(dash(sensorReading.id), meta)).toBe(false)
  })

  it('picks the displayed zone, its suffix and the bucket choices', () => {
    expect(displayZone('utc', 'Asia/Tokyo')).toBe('UTC')
    expect(displayZone('viewer', 'Asia/Tokyo', { timeZone: 'Europe/Berlin' })).toBe('Asia/Tokyo')
    expect(displayZone('business', 'Asia/Tokyo', { timeZone: 'Europe/Berlin' })).toBe('Europe/Berlin')
    expect(displayZone('business', 'Asia/Tokyo', { timeZone: null })).toBeNull()
    expect(displayZone('business', 'Asia/Tokyo', null, 'Europe/Istanbul')).toBe('Europe/Istanbul')
    expect(zoneSuffix('Europe/Berlin', 'Asia/Tokyo')).toBe('· Europe/Berlin')
    expect(zoneSuffix('UTC', 'Asia/Tokyo')).toBe('· UTC')
    expect(zoneSuffix('Asia/Tokyo', 'Asia/Tokyo')).toBeNull()
    expect(zoneSuffix('Asia/Istanbul', 'Europe/Istanbul')).toBeNull() // same rules, other name
    expect(zoneSuffix(null, 'Asia/Tokyo', 'per site')).toBe('· per site')
    expect(sameZoneRules('Europe/Berlin', 'Europe/Paris')).toBe(true)
    expect(sameZoneRules('Europe/Berlin', 'Europe/London')).toBe(false)
    expect(bucketChoices(plantSignal)).toEqual(['auto', 'productionDay', 'shift'])
    expect(bucketChoices(sensorReading)).toEqual(['auto'])
  })

  it('labels per-site buckets by production date and shift', () => {
    const result = { dates: ['2026-12-06', '2026-12-07'], shifts: ['Night', 'Early'] }
    expect(bucketLabel(result, 1, (d) => `<${d}>`)).toBe('<2026-12-07> · Early')
    expect(bucketLabel({ dates: ['2026-12-06'] }, 0, (d) => d)).toBe('2026-12-06')
    expect(bucketLabel({}, 0, (d) => d)).toBeNull()
  })
})

describe('business periods (shift, production day)', () => {
  const now = new Date('2026-12-07T13:00:00Z')
  it('are UNKNOWN in the client evaluator', () => {
    for (const period of ['thisShift', 'lastShift', 'productionDay', 'lastProductionDay'] as const) {
      expect(evaluate(plantProduct, { field: 'UpdatedAt', op: 'inPeriod', period }, { UpdatedAt: '2026-12-07T12:00:00Z' }, { now, timeZone: 'UTC' })).toBeNull()
      expect(evaluate(plantProduct, { field: 'ReleasedOn', op: 'inPeriod', period }, { ReleasedOn: '2026-12-07' }, { now, timeZone: 'UTC' })).toBeNull()
    }
  })

  it('never crash the period helpers (calendar-day approximation)', () => {
    expect(periodDays('productionDay', undefined, now.getTime(), 'Europe/Berlin')).toEqual({ start: '2026-12-07', end: '2026-12-08' })
    expect(periodDays('lastProductionDay', undefined, now.getTime(), 'Europe/Berlin')).toEqual({ start: '2026-12-06', end: '2026-12-07' })
    expect(periodInstants('thisShift', undefined, now.getTime(), 'UTC').start).toBe(Date.parse('2026-12-07T00:00:00Z'))
  })

  it('round-trip through the filter builder', () => {
    const fields = filterFields(plantProduct)
    const group: FilterGroup = { kind: 'group', id: 'r', op: 'and', children: [{ kind: 'condition', id: 'c', field: 'UpdatedAt', op: 'inPeriod', value: 'lastShift' }] }
    const criteria = compileFilter(group, fields)
    expect(criteria).toEqual({ field: 'UpdatedAt', op: 'inPeriod', period: 'lastShift' })
    const decoded = criteriaToFilter(criteria!, fields)
    expect(decoded.dropped).toBe(0)
    expect(compileFilter(decoded.group, fields)).toEqual(criteria)
  })
})

describe('business-time line and alarm times', () => {
  const bt: BusinessTime = {
    timeZone: 'Europe/Berlin', zoneSource: 'object', calendar: 'ThreeShift', at: '2026-12-07T13:03:00.000Z', local: '2026-12-07T14:03:00',
    offsetMinutes: 60, productionDate: '2026-12-07', productionDay: { start: '2026-12-07T05:00:00Z', end: '2026-12-08T05:00:00Z' },
    shift: { name: 'Early', start: '2026-12-07T05:00:00Z', end: '2026-12-07T13:00:00Z', productionDate: '2026-12-07' }, workingDay: true, holiday: null,
  }

  it('formats the site time in the site zone and the formatting locale, whatever the viewer zone', () => {
    setI18n({ locale: 'en', formatLocale: 'en-GB', timeZone: 'Asia/Tokyo' })
    expect(businessTimeText(bt)).toBe('Local time at site: 14:03 · Europe/Berlin (UTC+01:00) · production day 7 Dec · Early shift')
    expect(businessTimeText({ ...bt, shift: null, holiday: 'Christmas', productionDate: '2026-12-25' }, 'de-DE'))
      .toBe('Local time at site: 14:03 · Europe/Berlin (UTC+01:00) · production day 25. Dez. · Holiday: Christmas')
    setI18n({ locale: 'tr', formatLocale: 'tr-TR' })
    expect(businessTimeText({ ...bt, shift: null, workingDay: false })).toBe('Tesisteki yerel saat: 14:03 · Europe/Berlin (UTC+01:00) · üretim günü 7 Ara · Çalışılmayan gün')
  })

  it('shows alarm times in the alarm zone with a suffix only when it differs from the viewer zone', () => {
    setI18n({ locale: 'en', formatLocale: 'en-GB', timeZone: 'Europe/Berlin' })
    expect(formatAlarmTime('2026-12-07T13:03:00Z', 'Europe/Berlin', 'Asia/Tokyo', 'en-GB')).toBe('7 Dec 2026, 14:03 · Europe/Berlin')
    expect(formatAlarmTime('2026-12-07T13:03:00Z', 'Europe/Berlin', 'Europe/Berlin', 'en-GB')).toBe('7 Dec 2026, 14:03')
    expect(formatAlarmTime('2026-12-07T13:03:00Z', undefined, 'Europe/Berlin', 'en-GB')).toBe('7 Dec 2026, 14:03')
  })
})

describe('meta → zod: time zone and work calendar members', () => {
  const base = product.members.find((m) => m.name === 'Name')!
  const zone: MemberMeta = { ...base, name: 'TimeZone', required: false, nullable: true, maxLength: 64, timeZone: true, editorAlias: 'timeZone' }
  const calendar: MemberMeta = { ...base, name: 'Calendar', required: false, nullable: true, maxLength: 64, workCalendar: true, editorAlias: 'workCalendar' }
  const ok = (m: MemberMeta, v: unknown) => memberSchema(m).safeParse(v).success

  it('accepts IANA zones and empty, rejects unknown zones', () => {
    expect(ok(zone, 'Europe/Berlin')).toBe(true)
    expect(ok(zone, '')).toBe(true)
    expect(ok(zone, 'Mars/Olympus')).toBe(false)
    expect(memberSchema(zone).safeParse('Mars/Olympus').error?.issues[0]?.message).toBe('Choose a time zone from the list')
  })

  it('accepts calendar names and empty, rejects malformed names', () => {
    expect(ok(calendar, 'ThreeShift')).toBe(true)
    expect(ok(calendar, '')).toBe(true)
    expect(ok(calendar, '3Shift')).toBe(false)
    expect(ok(calendar, 'Three Shift')).toBe(false)
  })
})
