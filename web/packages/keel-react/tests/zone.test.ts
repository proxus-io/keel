import { describe, expect, it } from 'vitest'
import {
  instantToPicker, instantToWall, offsetLabel, parseWall, pickerToInstant, startOfDayInZone, zonedWallToInstant, zoneOffsetMinutes,
  type WallTime,
} from '../src/i18n/zone'
import { formatWallPattern } from '../src/editors/ZonedDateTimePicker'

const wall = (text: string): WallTime => parseWall(text)!
const iso = (ms: number) => new Date(ms).toISOString()

describe('zone conversions (independent of the process zone)', () => {
  it('round-trips the audit scenario: America/Chicago viewer on any browser shows and saves 06:00 for 12:00Z', () => {
    const instant = '2026-12-07T12:00:00.000Z'
    expect(instantToPicker(instant, 'America/Chicago')).toBe('2026-12-07 06:00:00')
    const back = pickerToInstant('2026-12-07 06:00:00', 'America/Chicago')!
    expect(iso(back.instant)).toBe(instant)
    expect(back.kind).toBe('ok')
  })

  it('converts in Asia/Tokyo (no DST) and Pacific/Kiritimati (UTC+14)', () => {
    expect(iso(zonedWallToInstant(wall('2026-03-29 02:30'), 'Asia/Tokyo').instant)).toBe('2026-03-28T17:30:00.000Z')
    expect(zoneOffsetMinutes(Date.UTC(2026, 0, 1), 'Pacific/Kiritimati')).toBe(840)
    const r = zonedWallToInstant(wall('2026-01-01 00:00'), 'Pacific/Kiritimati')
    expect(iso(r.instant)).toBe('2025-12-31T10:00:00.000Z')
    expect(instantToWall(r.instant, 'Pacific/Kiritimati')).toMatchObject({ year: 2026, month: 1, day: 1, hour: 0, minute: 0 })
  })

  it('Pacific/Kiritimati skipped 1994-12-31 entirely: a time that day moves forward by the 24 h gap', () => {
    const r = zonedWallToInstant(wall('1994-12-31 12:00'), 'Pacific/Kiritimati')
    expect(r.kind).toBe('gap')
    expect(instantToPicker(r.instant, 'Pacific/Kiritimati')).toBe('1995-01-01 12:00:00')
  })

  it('Europe/Berlin DST gap 2026-03-29 02:30 moves forward to 03:30 CEST', () => {
    const r = zonedWallToInstant(wall('2026-03-29 02:30'), 'Europe/Berlin')
    expect(r.kind).toBe('gap')
    expect(iso(r.instant)).toBe('2026-03-29T01:30:00.000Z')
    expect(instantToPicker(r.instant, 'Europe/Berlin')).toBe('2026-03-29 03:30:00')
  })

  it('Europe/Berlin DST overlap 2026-10-25 02:30 takes the earlier instant (CEST)', () => {
    const r = zonedWallToInstant(wall('2026-10-25 02:30'), 'Europe/Berlin')
    expect(r.kind).toBe('overlap')
    expect(iso(r.instant)).toBe('2026-10-25T00:30:00.000Z')
    // The later 02:30 (CET) exists too and shows the same wall time.
    expect(instantToPicker(Date.parse('2026-10-25T01:30:00Z'), 'Europe/Berlin')).toBe('2026-10-25 02:30:00')
  })

  it('America/Chicago gap and overlap (2026-03-08, 2026-11-01)', () => {
    expect(zonedWallToInstant(wall('2026-03-08 02:30'), 'America/Chicago')).toEqual({ instant: Date.parse('2026-03-08T08:30:00Z'), kind: 'gap' })
    expect(zonedWallToInstant(wall('2026-11-01 01:30'), 'America/Chicago')).toEqual({ instant: Date.parse('2026-11-01T06:30:00Z'), kind: 'overlap' })
    expect(zonedWallToInstant(wall('2026-11-01 03:00'), 'America/Chicago').kind).toBe('ok')
  })

  it('start of day is the zone midnight (23 h and 25 h days included)', () => {
    expect(iso(startOfDayInZone('2026-03-29', 'Europe/Berlin')!)).toBe('2026-03-28T23:00:00.000Z')
    expect(iso(startOfDayInZone('2026-03-30', 'Europe/Berlin')!)).toBe('2026-03-29T22:00:00.000Z')
    expect(iso(startOfDayInZone('2026-07-01', 'America/Chicago')!)).toBe('2026-07-01T05:00:00.000Z')
    expect(startOfDayInZone('nope', 'UTC')).toBeNull()
  })

  it('formats wall fields without a browser-local Date and labels offsets', () => {
    expect(formatWallPattern(wall('2026-03-29 02:30'), 'DD.MM.YYYY HH:mm')).toBe('29.03.2026 02:30')
    expect(formatWallPattern(wall('2026-03-29 00:05'), 'MM/DD/YYYY hh:mm A')).toBe('03/29/2026 12:05 AM')
    expect(offsetLabel(330)).toBe('UTC+05:30')
    expect(offsetLabel(-360)).toBe('UTC−06:00')
    expect(offsetLabel(0)).toBe('UTC')
  })

  it('rejects malformed wall text', () => {
    expect(parseWall('2026-13-01 00:00')).toBeNull()
    expect(parseWall('2026-02-01 24:00')).toBeNull()
    expect(pickerToInstant(null, 'UTC')).toBeNull()
  })
})
