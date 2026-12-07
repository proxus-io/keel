import { crit } from '../../api/criteria'
import type { Criteria, EntityMeta, QueryRequest, Scalar, SortSpec } from '../../api/types'
import { displayMember, isNumeric, type ListColumn } from '../../model'
import { startOfLocalDay } from '../../api/periods'
import { currentTimeZone } from '../../i18n/i18n'

/** UI state of one column filter. Each kind maps to a fixed criteria shape (see {@link columnFilterCriteria}). */
export type ColumnFilter =
  | { kind: 'text'; op: 'contains' | 'startsWith' | 'eq'; value: string }
  | { kind: 'range'; min?: number | string | null; max?: number | string | null }
  | { kind: 'in'; values: number[] }
  | { kind: 'bool'; value: boolean }
  | { kind: 'ref'; id: string; display?: string }
  | { kind: 'null'; isNull: boolean }

export type ColumnFilters = Record<string, ColumnFilter>

/** The filter kind a column offers, by data type (reference display paths filter by lookup on the reference member). */
export const filterKindFor = (column: ListColumn): ColumnFilter['kind'] | null => {
  if (!column.filterable) return null
  if (column.isReferencePath || column.member.reference) return 'ref'
  switch (column.dataType) {
    case 'string':
      return 'text'
    case 'int32':
    case 'int64':
    case 'decimal':
    case 'double':
    case 'date':
    case 'dateTime':
      return 'range'
    case 'enum':
      return 'in'
    case 'boolean':
      return 'bool'
    case 'guid':
      return 'ref'
    default:
      return null
  }
}

const isBlank = (v: unknown) => v === undefined || v === null || v === ''

/** Next calendar day of a "YYYY-MM-DD" string (UTC arithmetic, no time zone drift). */
export const nextDay = (date: string): string => {
  const d = new Date(`${date}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + 1)
  return d.toISOString().slice(0, 10)
}

/** The browser's IANA zone (fallback when the server sent none). */
const browserZone = (): string => Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'

/**
 * Midnight of a "YYYY-MM-DD" day in the viewer zone (`currentTimeZone()`, the one dates are shown in; else the browser's) as an ISO
 * instant: dateTime filters pick days in the zone the user sees, whatever the machine's zone is. A skipped (DST) midnight moves to the
 * first valid local time, like the server.
 */
export const localDayStart = (date: string, zone: string | undefined = currentTimeZone() ?? browserZone()): string =>
  new Date(startOfLocalDay(date, zone)).toISOString()

/** Converts one column filter to criteria, or null when the filter is empty. */
export const columnFilterCriteria = (column: ListColumn, filter: ColumnFilter): Criteria | null => {
  const member = column.member
  switch (filter.kind) {
    case 'text': {
      const value = filter.value.trim()
      if (!value) return null
      return crit.compare(column.field, filter.op, value)
    }
    case 'range': {
      const { min, max } = filter
      if (isBlank(min) && isBlank(max)) return null
      if (column.dataType === 'dateTime') {
        // Day granularity in local time: [min 00:00, max+1 00:00)
        return crit.and(
          isBlank(min) ? null : crit.ge(column.field, localDayStart(String(min))),
          isBlank(max) ? null : crit.lt(column.field, localDayStart(nextDay(String(max)))),
        )
      }
      const coerce = (v: number | string | null | undefined): Scalar =>
        isNumeric(column.dataType) ? Number(v) : String(v)
      if (!isBlank(min) && !isBlank(max)) return crit.between(column.field, coerce(min), coerce(max))
      return isBlank(min) ? crit.le(column.field, coerce(max)) : crit.ge(column.field, coerce(min))
    }
    case 'in':
      return filter.values.length === 0 ? null : crit.in(column.field, filter.values)
    case 'bool':
      return crit.eq(column.field, filter.value)
    case 'ref':
      // A display path ("Category.Name") filters on the reference member itself: exact, index-friendly and immune to
      // duplicate display texts.
      return filter.id ? crit.eq(member.name, filter.id) : null
    case 'null':
      return filter.isNull ? crit.isNull(member.name) : crit.isNotNull(member.name)
  }
}

/** Global search over the entity's display member (string display members only). */
export const searchCriteria = (entity: EntityMeta, search: string): Criteria | null => {
  const text = search.trim()
  if (!text) return null
  const display = displayMember(entity)
  if (!display || display.dataType !== 'string' || !display.canRead || !display.filterable) return null
  return crit.contains(display.name, text)
}

export const canSearch = (entity: EntityMeta): boolean => {
  const display = displayMember(entity)
  return !!display && display.dataType === 'string' && display.canRead && display.filterable
}

/** AND of every non-empty column filter and the global search. */
export const buildFilter = (
  entity: EntityMeta,
  columns: readonly ListColumn[],
  filters: ColumnFilters,
  search: string,
): Criteria | null => {
  const parts: Array<Criteria | null> = []
  for (const column of columns) {
    const filter = filters[column.id]
    if (filter) parts.push(columnFilterCriteria(column, filter))
  }
  parts.push(searchCriteria(entity, search))
  return crit.and(...parts)
}

/** Criteria selecting one group of a grouped list. */
export const groupCriteria = (groupField: string, key: Scalar | undefined): Criteria => crit.eqOrNull(groupField, key ?? null)

export interface TimeRange {
  from: string
  to: string
}

export interface ListRequestInput {
  entity: EntityMeta
  filter: Criteria | null
  sort: readonly SortSpec[]
  take: number
  timeRange?: TimeRange | null
}

/** The rows request of a list (no cursor); the cursor is bound by the server to entity, filter, sort and tenant. */
export const rowsRequest = ({ entity, filter, sort, take, timeRange }: ListRequestInput): QueryRequest => {
  const request: QueryRequest = { take }
  if (filter) request.filter = filter
  if (sort.length > 0) request.sort = sort.map((s) => (s.desc ? { field: s.field, desc: true } : { field: s.field }))
  if (entity.kind === 'telemetry' && timeRange) {
    request.from = timeRange.from
    request.to = timeRange.to
  }
  return request
}
