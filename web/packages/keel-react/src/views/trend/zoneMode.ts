// "Plant time / My time / UTC": the zone mode of trends and dashboards over entities with a business zone (state, requests, labels).
import { useState } from 'react'
import type { ZoneMode } from '../../api/calendarTypes'
import type { DashboardMeta } from '../../api/dashboardTypes'
import type { SeriesRequest, SeriesResult } from '../../api/trendTypes'
import type { EntityMeta, MetaDocument } from '../../api/types'
import { findEntity } from '../../model'

/** The modes the switch offers, in order ("Plant time", "My time", "UTC"). */
export const ZONE_SWITCH: readonly ZoneMode[] = ['business', 'viewer', 'utc']

/** Mode of a new view: the plant's own time. */
export const DEFAULT_ZONE_MODE: ZoneMode = 'business'

const STORAGE_PREFIX = 'keel.zoneMode.'

const storage = (): Storage | undefined => {
  try {
    return globalThis.localStorage ?? undefined
  } catch {
    return undefined
  }
}

/** The stored mode of a view (`dashboard:Demo.PlantTime`, `trend:Demo.MachineSignal`), else `fallback`. */
export const readZoneMode = (scope: string, fallback: ZoneMode = DEFAULT_ZONE_MODE): ZoneMode => {
  const value = storage()?.getItem(STORAGE_PREFIX + scope)
  return ZONE_SWITCH.some((m) => m === value) ? (value as ZoneMode) : fallback
}

/** Remembers the mode of a view (per browser, like the color scheme). */
export const writeZoneMode = (scope: string, mode: ZoneMode): void => {
  try {
    storage()?.setItem(STORAGE_PREFIX + scope, mode)
  } catch {
    // storage full or blocked: the choice lasts for this page only
  }
}

/** The mode of a view and its setter (persisted per scope). */
export const useZoneMode = (scope: string): [ZoneMode, (mode: ZoneMode) => void] => {
  const [mode, setMode] = useState<ZoneMode>(() => readZoneMode(scope))
  return [mode, (next: ZoneMode) => {
    writeZoneMode(scope, next)
    setMode(next)
  }]
}

/** Does a business zone apply to the entity (meta `businessZone`)? */
export const hasBusinessZone = (entity: EntityMeta | undefined): boolean => !!entity?.businessZone

/** Does any widget of the dashboard read an entity with a business zone? */
export const dashboardHasBusinessZone = (dashboard: DashboardMeta, meta: MetaDocument | undefined): boolean =>
  dashboard.widgets.some((w) => w.kind !== 'text' && hasBusinessZone(findEntity(meta, w.entity)))

/**
 * The zone part of a series request: entities with a business zone send `zoneMode` (no `timeZone`, which would win over it); others
 * keep the Phase A behavior (the viewer zone pinned as `timeZone`).
 */
export const seriesZone = (entity: EntityMeta, mode: ZoneMode, viewer: string): Pick<SeriesRequest, 'timeZone' | 'zoneMode'> =>
  hasBusinessZone(entity) ? { zoneMode: mode } : { timeZone: viewer }

/**
 * The zone the view shows times in: UTC, the viewer's, or the business zone the server answered with; null = per site (cross-site
 * business buckets). Before an answer, business mode assumes the organization's zone (else the viewer's).
 */
export const displayZone = (mode: ZoneMode, viewer: string, result?: Pick<SeriesResult, 'timeZone'> | null, tenant?: string): string | null => {
  if (mode === 'utc') return 'UTC'
  if (mode === 'viewer') return viewer
  if (result) return result.timeZone
  return tenant ?? viewer
}

/** Bucket choices of the trend view: `auto`, plus production days and shifts where a business zone applies. */
export const bucketChoices = (entity: EntityMeta): string[] => (hasBusinessZone(entity) ? ['auto', 'productionDay', 'shift'] : ['auto'])

/** Is a bucket a business-calendar bucket (labelled by dates / shifts)? */
export const isBusinessBucket = (bucket: string): boolean => bucket === 'productionDay' || bucket === 'shift'

/**
 * The label of bucket `i` from the answer's `dates` / `shifts` ("7 Dec · Early"), or null when the answer has none (time buckets).
 * `formatDate` formats a `YYYY-MM-DD` date.
 */
export const bucketLabel = (result: Pick<SeriesResult, 'dates' | 'shifts'>, i: number, formatDate: (date: string) => string): string | null => {
  const date = result.dates?.[i]
  const shift = result.shifts?.[i]
  if (date === undefined && shift === undefined) return null
  return [date === undefined ? null : formatDate(date), shift ?? null].filter((x): x is string => !!x).join(' · ')
}
