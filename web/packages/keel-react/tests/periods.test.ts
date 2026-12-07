import { afterEach, describe, expect, it } from 'vitest'
import { evaluate } from '../src/api/evaluate'
import { fromLocal, localDate, periodDays, periodInstants, startOfLocalDay } from '../src/api/periods'
import type { DatePeriod } from '../src/api/criteriaTypes'
import { setI18n } from '../src/i18n/i18n'
import { kpiRequests } from '../src/views/dashboard/dashboardModel'
import { localDayStart } from '../src/views/list/filterModel'
import { compileFilter, describeCondition, filterFields, type FilterGroup } from '../src/views/list/filterBuilder/filterTree'
import { criteriaToFilter } from '../src/views/list/filterBuilder/fromCriteria'
import { restoreFilter, storeFilter } from '../src/views/list/filterBuilder/filterStore'
import { product } from './fixtures'

// Every expectation names its zone explicitly, so the suite passes whatever TZ the machine runs in.
const at = (iso: string) => Date.parse(iso)
const iso = (ms: number) => new Date(ms).toISOString()

afterEach(() => setI18n({ timeZone: null }))

describe('local days in a zone', () => {
  it('cuts today at the zone midnight (boundary instants)', () => {
    // 2026-12-06T15:00Z is already 12-07 00:00 in Tokyo (+9); one millisecond earlier is still 12-06.
    expect(localDate(at('2026-12-06T15:00:00Z'), 'Asia/Tokyo')).toBe('2026-12-07')
    expect(localDate(at('2026-12-06T14:59:59.999Z'), 'Asia/Tokyo')).toBe('2026-12-06')
    // Chicago (-6 in winter): 12-07 05:59Z is still 12-06 23:59.
    expect(localDate(at('2026-12-07T05:59:59Z'), 'America/Chicago')).toBe('2026-12-06')
    expect(localDate(at('2026-12-07T06:00:00Z'), 'America/Chicago')).toBe('2026-12-07')
    expect(localDate(at('2026-12-07T06:00:00Z'), 'UTC')).toBe('2026-12-07')
  })

  it('finds local midnights across DST, with gaps moved forward and overlaps taking the earlier instant', () => {
    expect(iso(startOfLocalDay('2026-03-29', 'Europe/Berlin'))).toBe('2026-03-28T23:00:00.000Z')
    expect(iso(startOfLocalDay('2026-03-30', 'Europe/Berlin'))).toBe('2026-03-29T22:00:00.000Z')
    expect(iso(startOfLocalDay('2026-10-25', 'Europe/Berlin'))).toBe('2026-10-24T22:00:00.000Z')
    expect(iso(startOfLocalDay('2026-10-26', 'Europe/Berlin'))).toBe('2026-10-25T23:00:00.000Z')
    expect(iso(startOfLocalDay('2026-12-07', 'Europe/Istanbul'))).toBe('2026-12-06T21:00:00.000Z')
    // 02:30 does not exist in Berlin on 2026-03-29: moved to 03:00 CEST.
    expect(iso(fromLocal('2026-03-29', 150, 'Europe/Berlin'))).toBe('2026-03-29T01:00:00.000Z')
    // 02:30 happens twice on 2026-10-25: the earlier (CEST) instant.
    expect(iso(fromLocal('2026-10-25', 150, 'Europe/Berlin'))).toBe('2026-10-25T00:30:00.000Z')
    // A zone whose midnight is skipped (Santiago, 2026-09-06 00:00 → 01:00).
    expect(iso(startOfLocalDay('2026-09-06', 'America/Santiago'))).toBe('2026-09-06T04:00:00.000Z')
  })
})

describe('relative periods', () => {
  const now = at('2026-12-09T10:00:00Z') // Wednesday
  const cases: Array<[DatePeriod, number | undefined, string, string]> = [
    ['today', undefined, '2026-12-09', '2026-12-10'],
    ['yesterday', undefined, '2026-12-08', '2026-12-09'],
    ['tomorrow', undefined, '2026-12-10', '2026-12-11'],
    ['thisWeek', undefined, '2026-12-07', '2026-12-14'],
    ['lastWeek', undefined, '2026-11-30', '2026-12-07'],
    ['nextWeek', undefined, '2026-12-14', '2026-12-21'],
    ['thisMonth', undefined, '2026-12-01', '2027-01-01'],
    ['lastMonth', undefined, '2026-11-01', '2026-12-01'],
    ['thisQuarter', undefined, '2026-10-01', '2027-01-01'],
    ['lastQuarter', undefined, '2026-07-01', '2026-10-01'],
    ['thisYear', undefined, '2026-01-01', '2027-01-01'],
    ['lastYear', undefined, '2025-01-01', '2026-01-01'],
    ['lastNDays', 7, '2026-12-03', '2026-12-10'],
    ['nextNDays', 3, '2026-12-10', '2026-12-13'],
  ]
  it.each(cases)('%s (%s) in UTC', (period, days, start, end) => {
    expect(periodDays(period, days, now, 'UTC', 'mon')).toEqual({ start, end })
  })

  it('honours the week start', () => {
    expect(periodDays('thisWeek', undefined, now, 'UTC', 'sun')).toEqual({ start: '2026-12-06', end: '2026-12-13' })
    expect(periodDays('thisWeek', undefined, now, 'UTC', 'sat')).toEqual({ start: '2026-12-05', end: '2026-12-12' })
    // Sunday itself starts a Sunday week and ends a Monday week.
    const sunday = at('2026-12-06T12:00:00Z')
    expect(periodDays('thisWeek', undefined, sunday, 'UTC', 'sun').start).toBe('2026-12-06')
    expect(periodDays('thisWeek', undefined, sunday, 'UTC', 'mon').start).toBe('2026-11-30')
  })

  it('cuts DST weeks in Berlin with 167 and 169 hour weeks', () => {
    const spring = periodInstants('thisWeek', undefined, at('2026-03-26T12:00:00Z'), 'Europe/Berlin', 'mon')
    expect(iso(spring.start)).toBe('2026-03-22T23:00:00.000Z')
    expect(iso(spring.end)).toBe('2026-03-29T22:00:00.000Z')
    expect((spring.end - spring.start) / 3_600_000).toBe(167)
    const autumn = periodInstants('thisWeek', undefined, at('2026-10-22T12:00:00Z'), 'Europe/Berlin', 'mon')
    expect((autumn.end - autumn.start) / 3_600_000).toBe(169)
  })

  it('cuts DST weeks in Chicago and fixed-offset weeks in Istanbul', () => {
    const chicago = periodInstants('thisWeek', undefined, at('2026-03-10T12:00:00Z'), 'America/Chicago', 'sun')
    expect(iso(chicago.start)).toBe('2026-03-08T06:00:00.000Z')
    expect(iso(chicago.end)).toBe('2026-03-15T05:00:00.000Z')
    const istanbul = periodInstants('thisWeek', undefined, at('2026-03-26T12:00:00Z'), 'Europe/Istanbul', 'mon')
    expect((istanbul.end - istanbul.start) / 3_600_000).toBe(168)
    expect(iso(istanbul.start)).toBe('2026-03-22T21:00:00.000Z')
  })

  it('takes today from the zone: Tokyo is already tomorrow', () => {
    const late = at('2026-12-09T16:00:00Z')
    expect(periodDays('today', undefined, late, 'Asia/Tokyo').start).toBe('2026-12-10')
    expect(periodDays('today', undefined, late, 'America/Chicago').start).toBe('2026-12-09')
  })
})

describe('evaluating inPeriod and today on the client', () => {
  const now = new Date('2026-12-09T16:00:00Z') // Tokyo: 12-10 01:00
  it('compares date members with local dates', () => {
    const node = { field: 'ReleasedOn', op: 'inPeriod' as const, period: 'today' as const }
    expect(evaluate(product, node, { ReleasedOn: '2026-12-10' }, { now, timeZone: 'Asia/Tokyo' })).toBe(true)
    expect(evaluate(product, node, { ReleasedOn: '2026-12-10' }, { now, timeZone: 'America/Chicago' })).toBe(false)
    expect(evaluate(product, node, { ReleasedOn: '' }, { now, timeZone: 'Asia/Tokyo' })).toBeNull()
    expect(evaluate(product, { field: 'ReleasedOn', op: 'eq', var: 'today' }, { ReleasedOn: '2026-12-10' }, { now, timeZone: 'Asia/Tokyo' })).toBe(true)
  })

  it('compares date-time members with the instants of local midnights', () => {
    const week = { field: 'UpdatedAt', op: 'inPeriod' as const, period: 'lastNDays' as const, days: 2 }
    const ctx = { now, timeZone: 'Asia/Tokyo' }
    expect(evaluate(product, week, { UpdatedAt: '2026-12-08T15:00:00Z' }, ctx)).toBe(true) // Tokyo 12-09 00:00
    expect(evaluate(product, week, { UpdatedAt: '2026-12-08T14:59:59Z' }, ctx)).toBe(false)
    expect(evaluate(product, { field: 'UpdatedAt', op: 'ge', var: 'today' }, { UpdatedAt: '2026-12-09T15:00:00Z' }, ctx)).toBe(true)
    expect(evaluate(product, { field: 'UpdatedAt', op: 'ge', var: 'today' }, { UpdatedAt: '2026-12-09T14:59:00Z' }, ctx)).toBe(false)
  })

  it('uses the viewer zone by default', () => {
    setI18n({ timeZone: 'Asia/Tokyo' })
    expect(evaluate(product, { field: 'ReleasedOn', op: 'inPeriod', period: 'today' }, { ReleasedOn: '2026-12-10' }, { now })).toBe(true)
  })
})

describe('the filter builder keeps period tokens', () => {
  const fields = filterFields(product)
  const root = (op: 'inPeriod', value: string, days?: number): FilterGroup => ({
    kind: 'group', id: 'r', op: 'and',
    children: [{ kind: 'condition', id: 'c', field: 'ReleasedOn', op, value, ...(days !== undefined ? { days } : {}) }],
  })

  it('compiles, describes, stores and decodes a period', () => {
    expect(compileFilter(root('inPeriod', 'thisWeek'), fields)).toEqual({ field: 'ReleasedOn', op: 'inPeriod', period: 'thisWeek' })
    const n = root('inPeriod', 'lastNDays', 30)
    const criteria = compileFilter(n, fields)
    expect(criteria).toEqual({ field: 'ReleasedOn', op: 'inPeriod', period: 'lastNDays', days: 30 })
    expect(describeCondition(n.children[0] as never, fields)).toContain('30')
    expect(compileFilter(root('inPeriod', 'lastNDays'), fields)).toBeNull() // days missing
    const restored = restoreFilter(storeFilter(n), fields)
    expect(compileFilter(restored, fields)).toEqual(criteria)
    const decoded = criteriaToFilter(criteria!, fields)
    expect(decoded.dropped).toBe(0)
    expect(compileFilter(decoded.group, fields)).toEqual(criteria)
  })

  it('cuts dateTime day filters in the viewer zone', () => {
    setI18n({ timeZone: 'America/Chicago' })
    expect(localDayStart('2026-12-07')).toBe('2026-12-07T06:00:00.000Z')
    expect(localDayStart('2026-12-07', 'Asia/Tokyo')).toBe('2026-12-06T15:00:00.000Z')
  })
})

describe('KPI calendar periods', () => {
  const kpi = { id: 'K', kind: 'kpi' as const, caption: 'K', span: 3, entity: product.id, aggregate: 'count' as const }
  it('asks for this period against the previous one as tokens', () => {
    const { current, previous } = kpiRequests(product, { ...kpi, compare: { member: 'ReleasedOn', period: 'week' } }, Date.now())
    expect(current.filter).toEqual({ field: 'ReleasedOn', op: 'inPeriod', period: 'thisWeek' })
    expect(previous?.filter).toEqual({ field: 'ReleasedOn', op: 'inPeriod', period: 'lastWeek' })
    const fixed = kpiRequests(product, { ...kpi, compare: { member: 'UpdatedAt', period: 'day', timeZone: 'Asia/Tokyo' } }, Date.now())
    expect(fixed.current).toMatchObject({ filter: { field: 'UpdatedAt', op: 'inPeriod', period: 'today' }, timeZone: 'Asia/Tokyo' })
    expect(fixed.previous?.filter).toEqual({ field: 'UpdatedAt', op: 'inPeriod', period: 'yesterday' })
  })

  it('cuts rolling date comparisons at the viewer zone date', () => {
    const { current } = kpiRequests(product, { ...kpi, compare: { member: 'ReleasedOn', days: 1 } }, at('2026-12-06T16:00:00Z'), 'Asia/Tokyo')
    expect(current.filter).toEqual({ field: 'ReleasedOn', op: 'ge', value: '2026-12-06' })
  })
})
