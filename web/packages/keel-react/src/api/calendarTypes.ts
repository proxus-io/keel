// Wire types of business time zones and work calendars (meta `businessZone`, /api/data/{entity}/{id}/business-time, /api/calendars).

/**
 * Which zone cuts relative periods, buckets and labels of a request (`zoneMode` on query / groups / count / export / series bodies):
 * `business` = each row's (or the scope object's) business zone, `viewer` = the caller's zone (Phase A), `tenant` = the organization's,
 * `utc`. An explicit `timeZone` on the same request wins.
 */
export type ZoneMode = 'business' | 'viewer' | 'tenant' | 'utc'

/** `entity.businessZone`: where the business zone of a row comes from (absent when none, or a hop is unreadable for the caller). */
export interface BusinessZoneMeta {
  /** Reference names joined by '.', the last segment is the zone member (`Line.TimeZone`; `TimeZone` for the entity itself). */
  path: string
  /** The entity holding the `[TimeZone]` member. */
  zoneEntity: string
  zoneMember: string
  source: 'declared' | 'self' | 'containment' | 'scope'
  /** The zone entity is a tree: the nearest ancestor with a zone wins. */
  inherit?: boolean
  /** Some entity on the path has a `[WorkCalendar]` member: shifts are available. */
  calendar?: boolean
  /** Telemetry only: the member holding the scope object id and its entity. */
  scope?: { member: string; entity: string }
}

/** Days of the week as the server writes them (`mon` … `sun`). */
export type Weekday = 'mon' | 'tue' | 'wed' | 'thu' | 'fri' | 'sat' | 'sun'

/** Monday-first wire order. */
export const WEEKDAYS: readonly Weekday[] = ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun']

/** A shift of a work calendar: wall times `HH:mm`; `end <= start` crosses midnight; `days` = the weekdays the shift STARTS on. */
export interface CalendarShift {
  name: string
  caption?: string
  start: string
  end: string
  days: Weekday[]
}

/** A holiday (`yearly`: repeats every year on the same month / day). */
export interface CalendarHoliday {
  date: string
  name: string
  yearly?: boolean
}

/** The definition of a work calendar. */
export interface CalendarDefinition {
  /** `HH:mm` where a production day starts (default `00:00`). */
  productionDayStart?: string
  /** Default: the union of the shifts' days, Monday–Friday without shifts. */
  workingDays?: Weekday[]
  shifts?: CalendarShift[]
  holidays?: CalendarHoliday[]
}

/** A stored work calendar (`GET /api/calendars/{name}`). */
export interface WorkCalendar {
  id: string
  name: string
  caption: string
  version: string | number
  updatedAt: string
  definition: CalendarDefinition
}

/** `GET /api/calendars`: the tenant's calendars; `canManage`: the caller may create, change and delete them. */
export interface WorkCalendarList {
  items: WorkCalendar[]
  canManage: boolean
}

/** Body of `POST /api/calendars` (`PUT` sends caption and definition only). */
export interface WorkCalendarInput {
  name: string
  caption: string
  definition: CalendarDefinition
}

/** An instant range `[start, end)` (ISO). */
export interface InstantRange {
  start: string
  end: string
}

/** One occurrence of a shift. */
export interface ShiftOccurrence extends InstantRange {
  name: string
  /** The production day the shift belongs to (`YYYY-MM-DD`). */
  productionDate: string
}

/** `GET /api/data/{entity}/{id}/business-time`: the object's business time at `at` (default now). */
export interface BusinessTime {
  timeZone: string
  zoneSource: 'object' | 'tenant'
  calendar: string | null
  at: string
  /** Local wall time `YYYY-MM-DDTHH:mm:ss` in `timeZone`. */
  local: string
  offsetMinutes: number
  productionDate: string
  productionDay: InstantRange
  shift: ShiftOccurrence | null
  workingDay: boolean
  holiday: string | null
}

/** Body of `POST /api/data/{entity}/{id}/business-time`. */
export type BusinessTimeRequest =
  | { op: 'productionDate'; at: string }
  | { op: 'shiftAt'; at: string }
  | { op: 'shiftsBetween'; from: string; to: string }
  | { op: 'isWorkingDay'; date: string }

/** Every answer of the POST carries the zone and calendar used. */
interface BusinessTimeAnswer {
  timeZone: string
  calendar: string | null
}

export type ProductionDateAnswer = BusinessTimeAnswer & { productionDate: string; start: string; end: string }
export type ShiftAtAnswer = BusinessTimeAnswer & { shift: ShiftOccurrence | null }
export type ShiftsBetweenAnswer = BusinessTimeAnswer & { shifts: ShiftOccurrence[]; truncated: boolean }
export type WorkingDayAnswer = BusinessTimeAnswer & { date: string; workingDay: boolean; holiday: string | null }

/** The answer type of each `op`. */
export interface BusinessTimeAnswers {
  productionDate: ProductionDateAnswer
  shiftAt: ShiftAtAnswer
  shiftsBetween: ShiftsBetweenAnswer
  isWorkingDay: WorkingDayAnswer
}
