// Wire types of POST /api/data/{entity}/bulk (see Keel.AspNetCore BulkRequest / BulkEndpoints).
import type { Criteria } from './criteriaTypes'

/** allOrNothing (default): one failing row rolls everything back; validOnly: failing rows are reported, the rest is saved. */
export type BulkMode = 'allOrNothing' | 'validOnly'

/** One selected row and, when known, the `$version` it was read at (a row changed since is reported as `stale`). */
export interface BulkItem {
  id: string
  version?: string | null
}

/**
 * Body of POST /api/data/{entity}/bulk: the selection (`ids`, `items` or `all` with an optional `filter`) and either `set`
 * (member → value, `null` clears) or `delete: true`.
 */
export interface BulkRequest {
  ids?: string[]
  items?: BulkItem[]
  all?: boolean
  filter?: Criteria | null
  set?: Record<string, unknown>
  delete?: true
  mode?: BulkMode
  dryRun?: boolean
  reason?: string
}

export type BulkRowStatus = 'failed' | 'stale' | 'forbidden' | 'notFound'

export interface BulkMessage {
  member?: string
  text: string
  code?: string
}

/** Result of a bulk request; `rows` lists only the rows that were not changed for a reason. */
export interface BulkResult {
  status: 'committed' | 'rolledBack' | 'preview'
  mode: BulkMode
  dryRun: boolean
  total: number
  updated?: number
  unchanged?: number
  deleted?: number
  failed: number
  stale: number
  forbidden: number
  notFound: number
  rows: { id: string; status: BulkRowStatus; messages: BulkMessage[] }[]
}
