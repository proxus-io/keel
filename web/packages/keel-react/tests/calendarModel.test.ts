import { describe, expect, it } from 'vitest'
import type { CalendarDefinition } from '../src/api/calendarTypes'
import {
  crossesMidnight, MAX_HOLIDAYS, MAX_SHIFTS, newHoliday, newShift, shiftSummary, toDefinition, toForm, toggleDay, validateForm, weekdayLabels, weekOrder,
} from '../src/calendar/calendarModel'

const weekdays = ['mon', 'tue', 'wed', 'thu', 'fri'] as const

/** The demo's ThreeShift calendar (see the Phase B contract). */
const threeShift: CalendarDefinition = {
  productionDayStart: '06:00',
  shifts: [
    { name: 'Early', start: '06:00', end: '14:00', days: [...weekdays] },
    { name: 'Late', caption: 'Late shift', start: '14:00', end: '22:00', days: [...weekdays] },
    { name: 'Night', start: '22:00', end: '06:00', days: [...weekdays] },
  ],
  holidays: [
    { date: '2026-12-25', name: 'Christmas', yearly: true },
    { date: '2027-01-01', name: 'New Year', yearly: true },
    { date: '2026-05-14', name: 'Plant shutdown' },
  ],
}

const stored = { name: 'ThreeShift', caption: 'Three shifts', definition: threeShift }

describe('calendar editor model: definition ⇄ form', () => {
  it('round-trips a definition', () => {
    const form = toForm(stored)
    expect(form).toMatchObject({ name: 'ThreeShift', caption: 'Three shifts', productionDayStart: '06:00', workingDaysAuto: true })
    expect(form.shifts.map((s) => s.name)).toEqual(['Early', 'Late', 'Night'])
    expect(toDefinition(form)).toEqual(threeShift)
  })

  it('round-trips explicit working days (Monday-first on the wire)', () => {
    const def: CalendarDefinition = { ...threeShift, workingDays: ['mon', 'tue', 'wed', 'thu', 'fri', 'sat'] }
    const form = toForm({ ...stored, definition: def })
    expect(form.workingDaysAuto).toBe(false)
    expect(toDefinition(form)).toEqual(def)
    expect(toDefinition({ ...form, workingDays: ['sun', 'mon'] }).workingDays).toEqual(['mon', 'sun'])
  })

  it('fills defaults for a new calendar and for a sparse definition, and trims texts', () => {
    const fresh = toForm(null)
    expect(fresh).toMatchObject({ name: '', productionDayStart: '00:00', workingDaysAuto: true, shifts: [], holidays: [] })
    expect(toDefinition(fresh)).toEqual({ productionDayStart: '00:00', shifts: [], holidays: [] })
    const form = { ...fresh, shifts: [{ ...newShift(' A '), caption: '  ' }], holidays: [{ ...newHoliday('2026-10-29'), name: ' Republic Day ' }] }
    expect(toDefinition(form)).toEqual({
      productionDayStart: '00:00',
      shifts: [{ name: 'A', start: '06:00', end: '14:00', days: [...weekdays] }],
      holidays: [{ date: '2026-10-29', name: 'Republic Day', yearly: true }],
    })
  })

  it('marks shifts that cross midnight', () => {
    expect(crossesMidnight({ start: '22:00', end: '06:00' })).toBe(true)
    expect(crossesMidnight({ start: '06:00', end: '06:00' })).toBe(true) // 24 hours
    expect(crossesMidnight({ start: '06:00', end: '14:00' })).toBe(false)
    expect(shiftSummary(threeShift).map((s) => s.nextDay)).toEqual([false, false, true])
    expect(shiftSummary(threeShift)[1]?.name).toBe('Late shift')
  })
})

describe('calendar editor model: validation', () => {
  const valid = () => toForm(stored)

  it('accepts the demo calendar', () => {
    expect(validateForm(valid(), true)).toEqual({})
  })

  it('checks names like the server (calendar and shift names)', () => {
    expect(validateForm({ ...valid(), name: '3Shift' }, true).name).toBe('calendars.error.name')
    expect(validateForm({ ...valid(), name: 'x'.repeat(65) }, true).name).toBe('calendars.error.name')
    expect(validateForm({ ...valid(), name: 'A'.repeat(64) }, true).name).toBeUndefined()
    expect(validateForm({ ...valid(), name: '' }, false).name).toBeUndefined() // not editable after create
    const form = valid()
    form.shifts[1] = { ...form.shifts[1]!, name: 'early' }
    form.shifts[2] = { ...form.shifts[2]!, name: 'Night shift' }
    const errors = validateForm(form, false)
    expect(errors['shifts.1.name']).toBe('calendars.error.duplicateShift')
    expect(errors['shifts.2.name']).toBe('calendars.error.name')
  })

  it('checks times, days and limits', () => {
    const form = valid()
    form.productionDayStart = '24:00'
    form.shifts[0] = { ...form.shifts[0]!, start: '6:00', days: [] }
    form.workingDaysAuto = false
    form.workingDays = []
    const errors = validateForm(form, false)
    expect(errors).toMatchObject({
      productionDayStart: 'calendars.error.time', 'shifts.0.start': 'calendars.error.time', 'shifts.0.days': 'calendars.error.days',
      workingDays: 'calendars.error.days',
    })
    const many = { ...valid(), shifts: Array.from({ length: MAX_SHIFTS + 1 }, (_, i) => newShift(`S${i}`)) }
    expect(validateForm(many, false).shifts).toBe('calendars.error.maxShifts')
    const holidays = Array.from({ length: MAX_HOLIDAYS + 1 }, (_, i) => ({ ...newHoliday(new Date(Date.UTC(2026, 0, 1 + i)).toISOString().slice(0, 10)), name: 'H', yearly: false }))
    expect(validateForm({ ...valid(), holidays }, false).holidays).toBe('calendars.error.maxHolidays')
  })

  it('checks holiday dates, names and duplicates', () => {
    const form = valid()
    form.holidays.push({ ...newHoliday('2026-02-30'), name: 'Nope' }, { ...newHoliday('2030-12-25'), name: 'Again' }, { ...newHoliday('2026-06-01'), name: ' ' })
    const errors = validateForm(form, false)
    expect(errors['holidays.3.date']).toBe('calendars.error.date')
    expect(errors['holidays.4.date']).toBe('calendars.error.duplicateDate') // yearly 12-25 twice
    expect(errors['holidays.5.name']).toBe('calendars.error.holidayName')
  })
})

describe('weekdays in the formatting locale', () => {
  it('orders the week by its first day and names days in the locale', () => {
    expect(weekOrder('mon')).toEqual(['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun'])
    expect(weekOrder('sun')).toEqual(['sun', 'mon', 'tue', 'wed', 'thu', 'fri', 'sat'])
    expect(weekOrder('sat')[0]).toBe('sat')
    expect(weekdayLabels('en-US').mon).toBe('Mon')
    expect(weekdayLabels('de-DE').sun).toBe('So')
    expect(weekdayLabels('tr-TR').mon).toBe('Pzt')
  })

  it('toggles days and keeps them Monday-first', () => {
    expect(toggleDay(['fri', 'mon'], 'wed', true)).toEqual(['mon', 'wed', 'fri'])
    expect(toggleDay(['mon', 'wed'], 'mon', false)).toEqual(['wed'])
  })
})
