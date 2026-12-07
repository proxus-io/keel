// Pure helpers of scheduled reports and subscriptions: drafts from the places that offer "Schedule…" / "Notify me…", recurrence text,
// input validation and notification list math. No React here (unit-tested).
import type { Criteria } from '../api/criteriaTypes'
import type {
  AlarmSeverityName,
  ExportQuery,
  NotificationItem,
  Recurrence,
  RecurrenceType,
  Schedule,
  ScheduleFormat,
  ScheduleInput,
  ScheduleKind,
  ScheduleSource,
  WeekDay,
} from '../api/schedulesTypes'
import { WEEK_DAYS } from '../api/schedulesTypes'
import { formatInZone } from '../calendar/siteTime'
import { currentFormatLocale, t } from '../i18n/i18n'

/** What the schedule dialog opens with: a source and its kind, a suggested name and (when editing) the stored schedule. */
export interface ScheduleDraft {
  kind: ScheduleKind
  source: ScheduleSource
  name: string
  /** Set when editing an existing schedule. */
  schedule?: Schedule
}

export const MAX_NAME = 200
export const MIN_INTERVAL = 5
export const MAX_INTERVAL = 1440
const TIME = /^([01]\d|2[0-3]):[0-5]\d$/

/** The recurrence types offered for a kind (subscriptions add "interval" = immediately; reports start with daily). */
export const recurrenceTypes = (kind: ScheduleKind): RecurrenceType[] =>
  kind === 'subscription'
    ? ['interval', 'daily', 'weekdays', 'weekly']
    : ['daily', 'weekdays', 'weekly', 'monthly', 'productionDay', 'shiftEnd']

/** The default recurrence: reports every weekday 07:00, subscriptions checked every 5 minutes. */
export const defaultRecurrence = (kind: ScheduleKind, timeZone: string): Recurrence =>
  kind === 'subscription' ? { type: 'interval', minutes: MIN_INTERVAL } : { type: 'weekdays', time: '07:00', timeZone }

/** The formats of a source: exports CSV / XLSX, everything else an HTML / text message. */
export const formatsOf = (source: ScheduleSource): ScheduleFormat[] => (source.type === 'export' ? ['xlsx', 'csv'] : ['html'])

/** Converts a recurrence to another type, keeping the time and zone where both have them. */
export const changeRecurrenceType = (current: Recurrence, type: RecurrenceType, timeZone: string): Recurrence => {
  const time = 'time' in current ? current.time : '07:00'
  const zone = ('timeZone' in current && current.timeZone) || timeZone
  switch (type) {
    case 'daily':
    case 'weekdays':
      return { type, time, timeZone: zone }
    case 'weekly':
      return { type, time, days: 'days' in current ? current.days : ['mon'], timeZone: zone }
    case 'monthly':
      return { type, time, day: 'day' in current ? current.day : 1, timeZone: zone }
    case 'interval':
      return { type, minutes: 'minutes' in current ? current.minutes : MIN_INTERVAL }
    case 'productionDay':
      return { type, timeZone: zone, workingDaysOnly: true }
    case 'shiftEnd':
      return { type, timeZone: zone }
  }
}

/** Weekday names of the formatting locale ("Mon", "Pzt"); 2026-12-07 is a Monday. */
export const weekDayName = (day: WeekDay, locale: string = currentFormatLocale()): string =>
  new Intl.DateTimeFormat(locale, { weekday: 'short', timeZone: 'UTC' }).format(Date.UTC(2026, 11, 7 + WEEK_DAYS.indexOf(day)))

/** "Every weekday at 07:00 (Europe/Istanbul)", "Every 5 minutes", "At the end of every Early shift (Europe/Berlin)". */
export const recurrenceText = (r: Recurrence, locale: string = currentFormatLocale()): string => {
  const zone = 'timeZone' in r && r.timeZone ? r.timeZone : null
  const withZone = (text: string) => (zone ? `${text} (${zone})` : text)
  switch (r.type) {
    case 'daily':
      return withZone(t('schedules.rec.dailyText', { time: r.time }))
    case 'weekdays':
      return withZone(t('schedules.rec.weekdaysText', { time: r.time }))
    case 'weekly': {
      const days = WEEK_DAYS.filter((d) => r.days.includes(d)).map((d) => weekDayName(d, locale)).join(', ')
      return withZone(t('schedules.rec.weeklyText', { days, time: r.time }))
    }
    case 'monthly':
      return withZone(t('schedules.rec.monthlyText', { day: r.day, time: r.time }))
    case 'interval':
      return t('schedules.rec.intervalText', { minutes: r.minutes })
    case 'productionDay':
      return withZone(t('schedules.rec.productionDayText', { calendar: r.calendar ?? t('schedules.rec.defaultCalendar') }))
    case 'shiftEnd':
      return withZone(r.shift ? t('schedules.rec.shiftEndNamedText', { shift: r.shift }) : t('schedules.rec.shiftEndText'))
  }
}

/** Problems of a recurrence by field (empty: valid). */
export const recurrenceErrors = (r: Recurrence): Record<string, string> => {
  const errors: Record<string, string> = {}
  if ('time' in r && !TIME.test(r.time)) errors.time = t('schedules.invalid.time')
  if (r.type === 'weekly' && r.days.length === 0) errors.days = t('schedules.invalid.days')
  if (r.type === 'monthly' && (!Number.isInteger(r.day) || r.day < 1 || r.day > 31)) errors.day = t('schedules.invalid.day')
  if (r.type === 'interval' && (!Number.isInteger(r.minutes) || r.minutes < MIN_INTERVAL || r.minutes > MAX_INTERVAL))
    errors.minutes = t('schedules.invalid.minutes', { min: MIN_INTERVAL, max: MAX_INTERVAL })
  return errors
}

/** The request body of a draft as edited in the dialog (name trimmed; recipients without the owner and duplicates). */
export const scheduleInput = (
  draft: ScheduleDraft,
  edit: { name: string; format: ScheduleFormat; recurrence: Recurrence; recipients: readonly string[]; email: boolean; ownerId?: string | null },
): ScheduleInput => ({
  kind: draft.kind,
  name: edit.name.trim(),
  source: draft.source,
  format: edit.format,
  recurrence: edit.recurrence,
  recipients: [...new Set(edit.recipients)].filter((id) => id !== edit.ownerId),
  email: edit.email,
  ...(draft.schedule ? { enabled: draft.schedule.enabled } : {}),
})

// ---- Drafts of the entry points -------------------------------------------------------------------------------------------------

/** "Schedule…" in a list's export menu or variant menu: the list's current export request. */
export const exportDraft = (entity: { id: string; caption: string }, query: ExportQuery, label?: string | null): ScheduleDraft => ({
  kind: 'report',
  source: { type: 'export', entity: entity.id, query, ...(label ? { label } : {}) },
  name: label ? `${entity.caption} – ${label}` : entity.caption,
})

/** "Schedule…" of an object set: the export of its rows (`{"inSet": name}`) with the list's columns. */
export const objectSetExportDraft = (entity: { id: string; caption: string }, set: { name: string; caption: string }, select?: string[]): ScheduleDraft =>
  exportDraft(entity, { filter: { inSet: set.name } as Criteria, ...(select?.length ? { select } : {}) }, set.caption)

/** "Notify me…" of an object set: rows entering the set. */
export const objectSetSubscriptionDraft = (set: { name: string; caption: string }): ScheduleDraft => ({
  kind: 'subscription',
  source: { type: 'objectSet', set: set.name },
  name: t('schedules.draft.objectSet', { set: set.caption }),
})

/** "Schedule…" of a dashboard: a KPI snapshot. */
export const dashboardDraft = (dashboard: { id: string; caption: string }): ScheduleDraft => ({
  kind: 'report',
  source: { type: 'dashboard', dashboard: dashboard.id },
  name: dashboard.caption,
})

/** "Watch" of an object with a state machine: its transitions. */
export const watchDraft = (entity: { id: string; caption: string }, id: string, title?: string | null): ScheduleDraft => ({
  kind: 'subscription',
  source: { type: 'watch', entity: entity.id, ids: [id] },
  name: t('schedules.draft.watch', { object: title || entity.caption }),
})

/** "Notify me about alarms…": new alarms of at least `minSeverity` (a digest when `kind` is report). */
export const alarmsDraft = (minSeverity: AlarmSeverityName = 'critical', kind: ScheduleKind = 'subscription'): ScheduleDraft => ({
  kind,
  source: { type: 'alarms', minSeverity },
  name: t(kind === 'report' ? 'schedules.draft.alarmDigest' : 'schedules.draft.alarms', { severity: t(`alarms.severity.${minSeverity}`) }),
})

/** The dialog's draft of a stored schedule (editing). */
export const draftOf = (schedule: Schedule): ScheduleDraft => ({ kind: schedule.kind, source: schedule.source, name: schedule.name, schedule })

/** What a source is about, for the schedules table ("Export: Orders", "Dashboard", "Alarms ≥ Critical"). */
export const sourceText = (source: ScheduleSource, caption: (entity: string) => string = (e) => e): string => {
  switch (source.type) {
    case 'export':
      return source.label
        ? t('schedules.source.exportLabelText', { entity: caption(source.entity), label: source.label })
        : t('schedules.source.exportText', { entity: caption(source.entity) })
    case 'dashboard':
      return t('schedules.source.dashboardText', { dashboard: source.dashboard })
    case 'alarms':
      return t('schedules.source.alarmsText', { severity: t(`alarms.severity.${source.minSeverity ?? 'info'}`) })
    case 'objectSet':
      return t('schedules.source.objectSetText', { set: source.set })
    case 'watch':
      return t('schedules.source.watchText', { entity: caption(source.entity), count: source.ids?.length ?? 0 })
  }
}

/** Status badge of a schedule: paused (with reason) beats the last run's status. */
export const scheduleStatus = (s: Pick<Schedule, 'enabled' | 'pausedReason' | 'lastStatus'>): { key: string; color: string } => {
  if (!s.enabled || s.pausedReason) return { key: `schedules.paused.${s.pausedReason ?? 'manual'}`, color: 'gray' }
  switch (s.lastStatus) {
    case 'ok': return { key: 'schedules.status.ok', color: 'teal' }
    case 'empty': return { key: 'schedules.status.empty', color: 'blue' }
    case 'failed': return { key: 'schedules.status.failed', color: 'red' }
    case 'skipped': return { key: 'schedules.status.skipped', color: 'yellow' }
    default: return { key: 'schedules.status.never', color: 'gray' }
  }
}

/** An instant of a schedule in its zone ("8 Dec 2026, 07:00"); empty for null. */
export const runTime = (iso: string | null, zone: string | undefined, locale: string = currentFormatLocale()): string =>
  iso ? formatInZone(iso, zone ?? 'UTC', locale) : ''

/** The zone a schedule's times are shown in: its recurrence zone, else the viewer's. */
export const scheduleZone = (r: Recurrence, viewer: string): string => ('timeZone' in r && r.timeZone ? r.timeZone : viewer)

// ---- Notifications --------------------------------------------------------------------------------------------------------------

/** The bell's badge: the unread count, capped ("99+"); null when nothing is unread. */
export const unreadBadge = (unread: number | undefined): string | null =>
  !unread || unread <= 0 ? null : unread > 99 ? '99+' : String(unread)

/** Items after marking `ids` (or all) read locally (optimistic update before the refetch). */
export const markedRead = (items: readonly NotificationItem[], ids: readonly string[] | 'all', at: string): NotificationItem[] =>
  items.map((n) => (n.readAt === null && (ids === 'all' || ids.includes(n.id)) ? { ...n, readAt: at } : n))

/** Is a notification's file still downloadable at `now`? */
export const fileAvailable = (n: NotificationItem, now: number = Date.now()): boolean =>
  n.file !== null && Date.parse(n.file.expiresAt) > now

/** A file size as "12 KB" / "1.4 MB" in the formatting locale. */
export const fileSize = (bytes: number, locale: string = currentFormatLocale()): string => {
  const units = ['B', 'KB', 'MB', 'GB']
  let value = bytes
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit++
  }
  return `${new Intl.NumberFormat(locale, { maximumFractionDigits: unit === 0 ? 0 : 1 }).format(value)} ${units[unit]}`
}

/** The export draft of a list state, or null when nothing is exportable. */
export const scheduleExport = (entity: { id: string; caption: string }, query: ExportQuery | null, label?: string | null): ScheduleDraft | null =>
  query ? exportDraft(entity, query, label) : null
