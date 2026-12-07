import type { Criteria, SortSpec } from './criteriaTypes'

/** `GET /api/schedules/info`: what the caller may do (404 when schedules are off). */
export interface ScheduleInfo {
  canCreate: boolean
  canAdmin: boolean
  /** Whether e-mail delivery is configured. */
  mail: boolean
  /** The caller's anchor zone: the default zone of new schedules. */
  timeZone: string
  maxRecipients: number
  /** Work calendar names (production day / shift end recurrences). */
  calendars: string[]
}

export type ScheduleKind = 'report' | 'subscription'
export type ScheduleFormat = 'csv' | 'xlsx' | 'html'
export type AlarmSeverityName = 'info' | 'warning' | 'critical'
export type WeekDay = 'mon' | 'tue' | 'wed' | 'thu' | 'fri' | 'sat' | 'sun'

export const WEEK_DAYS: readonly WeekDay[] = ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun']

export interface ExportQuery {
  filter?: Criteria | null
  sort?: SortSpec[]
  select?: string[]
}

export type ScheduleSource =
  | { type: 'export'; entity: string; query: ExportQuery; label?: string }
  | { type: 'dashboard'; dashboard: string }
  | { type: 'alarms'; minSeverity?: AlarmSeverityName; scopeEntity?: string; scope?: string }
  | { type: 'objectSet'; set: string }
  | { type: 'watch'; entity: string; ids?: string[]; filter?: Criteria | null }

export type ScheduleSourceType = ScheduleSource['type']

export type Recurrence =
  | { type: 'daily' | 'weekdays'; time: string; timeZone?: string }
  | { type: 'weekly'; time: string; days: WeekDay[]; timeZone?: string }
  | { type: 'monthly'; time: string; day: number; timeZone?: string }
  | { type: 'interval'; minutes: number }
  | { type: 'productionDay'; calendar?: string; timeZone?: string; workingDaysOnly?: boolean }
  | { type: 'shiftEnd'; calendar?: string; shift?: string; timeZone?: string }

export type RecurrenceType = Recurrence['type']

export type PausedReason = 'manual' | 'forbidden' | 'inactive' | 'failures'
export type RunStatus = 'ok' | 'empty' | 'failed' | 'skipped'

export interface Schedule {
  id: string
  version: number
  kind: ScheduleKind
  name: string
  ownerId: string
  ownerName: string
  enabled: boolean
  pausedReason: PausedReason | null
  source: ScheduleSource
  format: ScheduleFormat
  recurrence: Recurrence
  /** Other users' ids; the owner always receives. */
  recipients: string[]
  email: boolean
  nextRunAt: string | null
  lastRunAt: string | null
  lastStatus: RunStatus | null
  lastMessage: string | null
  createdAt: string
  updatedAt: string
  canEdit: boolean
}

/** Body of `POST /api/schedules` and `PUT /api/schedules/{id}`. */
export interface ScheduleInput {
  kind: ScheduleKind
  name: string
  source: ScheduleSource
  format?: ScheduleFormat
  recurrence: Recurrence
  recipients?: string[]
  email?: boolean
  enabled?: boolean
}

export interface ScheduleList {
  items: Schedule[]
}

export interface ScheduleRunResult {
  status: RunStatus | 'paused'
  message: string | null
  notifications: number
}

export interface NextRuns {
  timeZone: string
  runs: string[]
}

export type NotificationKind = 'report' | 'alarm' | 'objectSet' | 'watch' | 'system'

export interface NotificationFile {
  id: string
  fileName: string
  size: number
  contentType: string
  expiresAt: string
}

export interface NotificationItem {
  id: string
  kind: NotificationKind
  title: string
  /** Plain text (newlines), formatted for the reader by the server. */
  body: string
  createdAt: string
  readAt: string | null
  scheduleId: string | null
  file: NotificationFile | null
  link: { entity: string; id: string } | null
}

export interface NotificationPage {
  items: NotificationItem[]
  unread: number
  next: string | null
}
