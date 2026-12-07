// Wire contracts of the runtime dashboard endpoints (server: src/Keel.AspNetCore/Dashboards/*).

import type { DashboardDoc, WidgetQuery } from './doc'

// ---- storage: /api/dashboards ----------------------------------------------------------------------------------------------
// GET    /api/dashboards                      → { items: DashboardSummary[], canCreate, canShare }
// POST   /api/dashboards                      body { doc, sharing? }             → 201 DashboardRecord (Location)
// GET    /api/dashboards/{id}                 → DashboardRecord (ETag = version)
// PUT    /api/dashboards/{id}  If-Match       body { doc, sharing?, message? }   → DashboardRecord
// DELETE /api/dashboards/{id}  If-Match       → 204
// GET    /api/dashboards/{id}/versions        → { items: { version, updatedAt, updatedBy, message }[] }
// GET    /api/dashboards/{id}/versions/{v}    → DashboardRecord (that version, read-only)
// POST   /api/dashboards/{id}/restore/{v}     If-Match → DashboardRecord (new version = copy of v)
// POST   /api/dashboards/{id}/duplicate       body { title? } → 201 DashboardRecord (personal copy)
// POST   /api/dashboards/from-code/{module.name} → 201 DashboardRecord (personal editable copy of a code dashboard)
// Code dashboards (C# Dashboard classes) are listed too, with kind "code" and canEdit false.

export type DashboardScope = 'personal' | 'roles' | 'tenant'

export interface DashboardSharing {
  scope: DashboardScope
  /** Roles that may VIEW when scope = roles. */
  roles?: string[]
  /** Users or roles that may EDIT besides the owner (shared dashboards only). */
  editors?: { roles?: string[] }
}

export interface DashboardSummary {
  id: string
  kind: 'runtime' | 'code'
  title: string
  folder: string
  tags: string[]
  sharing: DashboardSharing
  ownerName?: string
  updatedAt?: string
  version?: number
  canEdit: boolean
  mine: boolean
  /** Context entity of a context dashboard (listed on that entity's detail view). */
  contextEntity?: string
}

export interface DashboardRecord extends DashboardSummary {
  doc: DashboardDoc
  /** Widgets the viewer cannot read: rendered as a "no access" stub (never their queries' data). */
  hiddenElements: string[]
}

// ---- data: POST /api/dashboards/query --------------------------------------------------------------------------------------
// Executes widget queries AS THE VIEWER (same rights as the regular APIs; editor previews use the same endpoint).
// Max 64 queries per call; each query has its own status, one failing query never fails the batch.

/** Variable value meaning "all" (object/choice variables with includeAll). */
export const ALL_VARIABLE_VALUE = '$__all'

export interface DashboardQueryRequest {
  time: { from: string; to?: string; zone?: string }
  /** Values per variable. `["$__all"]` (ALL_VARIABLE_VALUE) = all: the condition is removed. No value = the condition matches nothing.
   * Values compared with a reference member or the key (and `ids` params) must name objects the viewer can read; others are dropped. */
  variables?: Record<string, string[]>
  /** Context object of a context dashboard (variable `this`). */
  context?: { entity: string; id: string }
  /** Target point count for bucketed series (≈ widget pixel width). */
  queries: { widget: string; width?: number; query: WidgetQuery; time?: { from: string; to?: string; zone?: string } }[]
}

export interface DashboardQueryResponse {
  /** Resolved absolute range and zone (for axes and the time badge). */
  time: { from: string; to: string; zone: string }
  results: QueryResult[]
}

export type QueryResult =
  | { widget: string; ref: string; status: 'ok'; frame: DataFrame; truncated?: boolean }
  | { widget: string; ref: string; status: 'forbidden' } // nothing about the data is revealed
  | { widget: string; ref: string; status: 'error'; code: string; message: string } // code: the regular API's problem code, 'invalid', 'timeout' or 'internal'

/**
 * Column-oriented result (Grafana-style frame). Time series: fields[0] is "time" (epoch ms), one field per series value
 * (name "Avg(Value)", `series` = split key, "$other" for the rest; production-day / shift buckets add "date" / "shift" string fields).
 * Rows: one field per column. Groups / totals: the groupBy key, "count" (when a {"fn":"count"} aggregate is asked or none at all),
 * one field per aggregate with a field ("Sum(Price)").
 * Latest: one row per object: "id", then per series a number field (series name) and a time field ("<series>.time").
 * Alarms: one row per alarm (id, rule, caption, severity, state, message, scopeEntity, scopeId, scopeName, value, raisedAt, ...).
 * Values are numbers, strings, booleans or null.
 */
export interface DataFrame {
  fields: FrameField[]
  /** Previous-period value(s) for stat compare, keyed by field name. */
  previous?: Record<string, number | null>
  /** Live subscription key when the query asked for live (see below). */
  live?: string
}

export interface FrameField {
  name: string
  type: 'time' | 'number' | 'string' | 'boolean' | 'id'
  /** Display caption (translated member caption, series key). */
  caption?: string
  /** Entity/member the field came from (drill-down, formatting, cross-filter). */
  entity?: string
  member?: string
  /** Split-by key of a telemetry series, or the object id of a latest-value row. */
  series?: string
  unit?: string
  values: (number | string | boolean | null)[]
  /** Client-side only (never sent by the server): the original values when `values` were replaced for display (enum names behind
   * enum captions, see data/enumCaptions.ts). */
  raw?: (number | string | boolean | null)[]
}

// ---- live: SSE /api/events + PUT /api/live/subscriptions -------------------------------------------------------------------
// The SSE `hello` event carries { connection: "<id>" }. The client registers interests:
// PUT /api/live/subscriptions { connection, items: LiveSubscription[] } (replaces the set; [] clears) → { accepted: string[], rejected: {key, reason}[] }
// The server then pushes `telemetry` events: { key, seq, t: number[], values: Record<field, (number|null)[]> } coalesced to
// ≤ maxHz per subscription (mode window: per tick min/max/last arrays as field.min / field.max / field). A `gap` event
// { key, from } asks the client to backfill from history (queue overflow, reconnect, node failover).

export interface LiveSubscription {
  /** Client-chosen key (echoed in events). */
  key: string
  entity: string
  /** Telemetry: filter + fields; objects with [TimeSeries]: ids + series. */
  filter?: unknown
  fields?: string[]
  ids?: string[]
  splitBy?: string
  mode: 'last' | 'window'
  maxHz?: number
}
