import { afterEach, describe, expect, it } from 'vitest'
import { notificationsQuery } from '../src/api/schedulesApi'
import type { NotificationItem, Recurrence, Schedule } from '../src/api/schedulesTypes'
import { setI18n } from '../src/i18n/i18n'
import {
  alarmsDraft,
  changeRecurrenceType,
  dashboardDraft,
  defaultRecurrence,
  draftOf,
  exportDraft,
  fileAvailable,
  fileSize,
  formatsOf,
  markedRead,
  objectSetExportDraft,
  objectSetSubscriptionDraft,
  recurrenceErrors,
  recurrenceText,
  recurrenceTypes,
  scheduleExport,
  scheduleInput,
  scheduleStatus,
  sourceText,
  unreadBadge,
  watchDraft,
} from '../src/schedules/scheduleModel'
import { closeScheduleDialog, openScheduleDialog, scheduleDialogDraft, subscribeScheduleDialog } from '../src/schedules/scheduleBus'
import { paths } from '../src/shell/paths'

afterEach(() => setI18n({ locale: 'en', timeZone: null, requested: null, formatLocale: null }))

const ORDERS = { id: 'Demo.Order', caption: 'Orders' }

describe('recurrence text', () => {
  it('names every type with its wall time and zone', () => {
    expect(recurrenceText({ type: 'weekdays', time: '07:00', timeZone: 'Europe/Istanbul' }, 'en')).toBe('Every weekday at 07:00 (Europe/Istanbul)')
    expect(recurrenceText({ type: 'daily', time: '18:30', timeZone: 'UTC' }, 'en')).toBe('Every day at 18:30 (UTC)')
    expect(recurrenceText({ type: 'weekly', time: '08:00', days: ['fri', 'mon'], timeZone: 'Europe/Berlin' }, 'en'))
      .toBe('Every Mon, Fri at 08:00 (Europe/Berlin)')
    expect(recurrenceText({ type: 'monthly', time: '06:00', day: 31, timeZone: 'America/Chicago' }, 'en'))
      .toBe('Monthly on day 31 at 06:00 (America/Chicago)')
    expect(recurrenceText({ type: 'interval', minutes: 5 })).toBe('Every 5 minutes')
    expect(recurrenceText({ type: 'interval', minutes: 1 })).toBe('Every minute')
    expect(recurrenceText({ type: 'shiftEnd', shift: 'Early', timeZone: 'Europe/Berlin' })).toBe('End of every Early shift (Europe/Berlin)')
    expect(recurrenceText({ type: 'productionDay', timeZone: 'UTC' })).toBe('Start of every production day (Default calendar) (UTC)')
  })

  it('uses the UI language for texts and the formatting locale for weekday names', () => {
    setI18n({ locale: 'tr' })
    expect(recurrenceText({ type: 'weekly', time: '07:00', days: ['mon'], timeZone: 'Europe/Istanbul' }, 'tr')).toBe('Her Pzt 07:00 (Europe/Istanbul)')
    expect(recurrenceText({ type: 'interval', minutes: 15 })).toBe('Her 15 dakikada')
  })
})

describe('recurrence editing', () => {
  it('offers interval for subscriptions and calendars for reports', () => {
    expect(recurrenceTypes('subscription')[0]).toBe('interval')
    expect(recurrenceTypes('report')).toContain('shiftEnd')
    expect(recurrenceTypes('report')).not.toContain('interval')
    expect(defaultRecurrence('report', 'Europe/Istanbul')).toEqual({ type: 'weekdays', time: '07:00', timeZone: 'Europe/Istanbul' })
    expect(defaultRecurrence('subscription', 'UTC')).toEqual({ type: 'interval', minutes: 5 })
  })

  it('keeps time and zone when the type changes', () => {
    const r: Recurrence = { type: 'daily', time: '06:15', timeZone: 'Europe/Berlin' }
    expect(changeRecurrenceType(r, 'weekly', 'UTC')).toEqual({ type: 'weekly', time: '06:15', days: ['mon'], timeZone: 'Europe/Berlin' })
    expect(changeRecurrenceType(r, 'monthly', 'UTC')).toEqual({ type: 'monthly', time: '06:15', day: 1, timeZone: 'Europe/Berlin' })
    expect(changeRecurrenceType({ type: 'interval', minutes: 10 }, 'daily', 'UTC')).toEqual({ type: 'daily', time: '07:00', timeZone: 'UTC' })
    expect(changeRecurrenceType(r, 'interval', 'UTC')).toEqual({ type: 'interval', minutes: 5 })
  })

  it('validates times, days, day of month and intervals', () => {
    expect(recurrenceErrors({ type: 'daily', time: '07:00' })).toEqual({})
    expect(Object.keys(recurrenceErrors({ type: 'daily', time: '24:00' }))).toEqual(['time'])
    expect(Object.keys(recurrenceErrors({ type: 'weekly', time: '07:00', days: [] }))).toEqual(['days'])
    expect(Object.keys(recurrenceErrors({ type: 'monthly', time: '07:00', day: 32 }))).toEqual(['day'])
    expect(Object.keys(recurrenceErrors({ type: 'interval', minutes: 2 }))).toEqual(['minutes'])
    expect(recurrenceErrors({ type: 'interval', minutes: 1440 })).toEqual({})
  })
})

describe('drafts and input', () => {
  it('builds an export draft from the list state', () => {
    const query = { filter: { field: 'Status', op: 'eq', value: 'New' }, sort: [{ field: 'OrderedOn', desc: true }], select: ['Number'] } as never
    const draft = exportDraft(ORDERS, query, 'Open orders')
    expect(draft).toEqual({ kind: 'report', name: 'Orders – Open orders', source: { type: 'export', entity: 'Demo.Order', query, label: 'Open orders' } })
    expect(scheduleExport(ORDERS, null)).toBeNull()
    expect(scheduleExport(ORDERS, { select: ['Number'] })?.name).toBe('Orders')
    expect(formatsOf(draft.source)).toEqual(['xlsx', 'csv'])
  })

  it('builds object set, dashboard, watch and alarm drafts', () => {
    expect(objectSetExportDraft(ORDERS, { name: 'Late', caption: 'Late orders' }).source).toEqual({
      type: 'export', entity: 'Demo.Order', query: { filter: { inSet: 'Late' } }, label: 'Late orders',
    })
    expect(objectSetSubscriptionDraft({ name: 'Late', caption: 'Late orders' })).toMatchObject({ kind: 'subscription', source: { type: 'objectSet', set: 'Late' } })
    expect(dashboardDraft({ id: 'Demo.Operations', caption: 'Operations' })).toMatchObject({ kind: 'report', source: { type: 'dashboard', dashboard: 'Demo.Operations' } })
    expect(watchDraft(ORDERS, 'o1', 'SO-1')).toMatchObject({ kind: 'subscription', name: 'Changes of SO-1', source: { type: 'watch', entity: 'Demo.Order', ids: ['o1'] } })
    expect(alarmsDraft()).toMatchObject({ kind: 'subscription', name: 'New alarms (Critical and above)', source: { type: 'alarms', minSeverity: 'critical' } })
    expect(alarmsDraft('warning', 'report').name).toBe('Alarm digest (Warning and above)')
    expect(formatsOf({ type: 'dashboard', dashboard: 'x' })).toEqual(['html'])
  })

  it('trims the name and drops the owner and duplicate recipients', () => {
    const draft = exportDraft(ORDERS, { select: ['Number'] })
    const input = scheduleInput(draft, {
      name: '  Weekly  ', format: 'csv', recurrence: { type: 'daily', time: '07:00', timeZone: 'UTC' },
      recipients: ['u2', 'owner', 'u2', 'u3'], email: true, ownerId: 'owner',
    })
    expect(input).toEqual({
      kind: 'report', name: 'Weekly', source: draft.source, format: 'csv', recurrence: { type: 'daily', time: '07:00', timeZone: 'UTC' },
      recipients: ['u2', 'u3'], email: true,
    })
  })
})

const schedule = (patch: Partial<Schedule> = {}): Schedule => ({
  id: 's1', version: 3, kind: 'report', name: 'Orders', ownerId: 'o', ownerName: 'Owner', enabled: true, pausedReason: null,
  source: { type: 'export', entity: 'Demo.Order', query: {} }, format: 'xlsx', recurrence: { type: 'weekdays', time: '07:00', timeZone: 'UTC' },
  recipients: [], email: false, nextRunAt: null, lastRunAt: null, lastStatus: null, lastMessage: null, createdAt: '', updatedAt: '', canEdit: true,
  ...patch,
})

describe('schedule list model', () => {
  it('shows paused before the last run status', () => {
    expect(scheduleStatus(schedule()).key).toBe('schedules.status.never')
    expect(scheduleStatus(schedule({ lastStatus: 'failed' }))).toEqual({ key: 'schedules.status.failed', color: 'red' })
    expect(scheduleStatus(schedule({ lastStatus: 'ok', pausedReason: 'forbidden' })).key).toBe('schedules.paused.forbidden')
    expect(scheduleStatus(schedule({ enabled: false })).key).toBe('schedules.paused.manual')
  })

  it('describes sources and edits stored schedules', () => {
    expect(sourceText({ type: 'export', entity: 'Demo.Order', query: {}, label: 'Open' }, () => 'Orders')).toBe('Export: Orders · Open')
    expect(sourceText({ type: 'export', entity: 'Demo.Order', query: {} }, () => 'Orders')).toBe('Export: Orders')
    expect(sourceText({ type: 'watch', entity: 'Demo.Order', ids: ['a', 'b'] }, () => 'Orders')).toBe('Orders: state changes of 2 objects')
    const s = schedule()
    expect(draftOf(s)).toEqual({ kind: 'report', source: s.source, name: 'Orders', schedule: s })
    expect(scheduleInput(draftOf(s), { name: 'Orders', format: 'xlsx', recurrence: s.recurrence, recipients: [], email: false }).enabled).toBe(true)
  })

  it('routes to the schedules page', () => {
    expect(paths.schedules()).toBe('/_keel/schedules')
  })
})

describe('schedule dialog bus', () => {
  it('opens and closes with a draft and notifies subscribers', () => {
    let calls = 0
    const off = subscribeScheduleDialog(() => calls++)
    const draft = alarmsDraft()
    openScheduleDialog(draft)
    expect(scheduleDialogDraft()).toBe(draft)
    closeScheduleDialog()
    expect(scheduleDialogDraft()).toBeNull()
    off()
    openScheduleDialog(draft)
    expect(calls).toBe(2)
    closeScheduleDialog()
  })
})

const note = (id: string, readAt: string | null, file: NotificationItem['file'] = null): NotificationItem => ({
  id, kind: 'report', title: id, body: '', createdAt: '2026-12-07T07:00:00Z', readAt, scheduleId: null, file, link: null,
})

describe('notifications', () => {
  it('caps the badge and hides it when nothing is unread', () => {
    expect(unreadBadge(0)).toBeNull()
    expect(unreadBadge(undefined)).toBeNull()
    expect(unreadBadge(7)).toBe('7')
    expect(unreadBadge(150)).toBe('99+')
  })

  it('marks read locally (some or all) without touching read items', () => {
    const items = [note('a', null), note('b', null), note('c', '2026-12-06T00:00:00Z')]
    expect(markedRead(items, ['a'], 'T').map((n) => n.readAt)).toEqual(['T', null, '2026-12-06T00:00:00Z'])
    expect(markedRead(items, 'all', 'T').map((n) => n.readAt)).toEqual(['T', 'T', '2026-12-06T00:00:00Z'])
  })

  it('knows when a report file expired and formats its size', () => {
    const file = { id: 'f', fileName: 'Orders.xlsx', size: 1536, contentType: 'x', expiresAt: '2026-12-08T07:00:00Z' }
    expect(fileAvailable(note('a', null, file), Date.parse('2026-12-07T08:00:00Z'))).toBe(true)
    expect(fileAvailable(note('a', null, file), Date.parse('2026-12-09T08:00:00Z'))).toBe(false)
    expect(fileAvailable(note('a', null))).toBe(false)
    expect(fileSize(1536, 'en')).toBe('1.5 KB')
    expect(fileSize(12, 'en')).toBe('12 B')
    expect(fileSize(3 * 1024 * 1024, 'tr')).toBe('3 MB')
  })

  it('builds the list query string', () => {
    expect(notificationsQuery({})).toBe('')
    expect(notificationsQuery({ take: 30, cursor: 'abc', unread: true })).toBe('?take=30&cursor=abc&unread=true')
  })
})
