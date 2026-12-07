// The runtime state a dashboard's widgets share (time, variables, context object, cross-filter, refresh, kiosk / edit flags).

import { createContext, use } from 'react'
import type { DashboardTime } from '../model/doc'
import type { CrossFilter } from './requests'

export interface DashboardRuntime {
  /** The effective range (picker state or doc.time). */
  time: { from: string; to?: string; zone?: string }
  variables: Record<string, string[]>
  context?: { entity: string; id: string }
  /** Auto refresh in seconds (0 = off). */
  refresh: number
  crossFilter: CrossFilter | null
  setCrossFilter?: (filter: CrossFilter | null) => void
  /** Brush-to-zoom of time series (absolute ISO instants). */
  setTime?: (range: { from: string; to: string }) => void
  editing: boolean
  kiosk: boolean
}

export const defaultRuntime = (time: DashboardTime | { from: string; to?: string; zone?: string }): DashboardRuntime => ({
  time: { from: time.from, ...(time.to ? { to: time.to } : {}), ...(time.zone ? { zone: time.zone } : {}) },
  variables: {},
  refresh: 0,
  crossFilter: null,
  editing: false,
  kiosk: false,
})

export const DashboardRuntimeContext = createContext<DashboardRuntime | null>(null)

/** The dashboard runtime of the surrounding canvas (a widget rendered alone, e.g. a builder preview, gets "last 6 hours"). */
export const useDashboardRuntime = (): DashboardRuntime => use(DashboardRuntimeContext) ?? FALLBACK

const FALLBACK = defaultRuntime({ from: 'now-6h' })
