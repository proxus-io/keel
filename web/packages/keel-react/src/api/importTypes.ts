/** Wire types of the import endpoints (`POST /data/{entity}/import`, `/imports/{id}/…`). */

export type ImportFileFormat = 'csv' | 'xlsx'
export type ImportMatchMode = 'display' | 'key' | 'id'
export type ImportNumberFormat = 'comma' | 'dot'
export type ImportDateFormat = 'dmy' | 'mdy' | 'ymd'
export type ImportDelimiter = 'comma' | 'semicolon' | 'tab' | 'pipe'
export type ImportRowStatus = 'new' | 'update' | 'unchanged' | 'error' | 'skipped' | 'failed'
export type ImportCommitMode = 'validOnly' | 'allOrNothing'

/** A member a file column may map to (only what the caller may create, write or match by). */
export interface ImportMember {
  name: string
  caption: string
  dataType: string
  required: boolean
  /** The caller may set it on new rows / on existing rows. */
  create: boolean
  write: boolean
  /** The key or the entity's [ImportKey]: a column of it matches existing rows. */
  match?: boolean
  isKey?: boolean
  /** Reference target entity id and the match modes the caller may use. */
  reference?: string
  matchModes?: ImportMatchMode[]
  /** Captions of the target members matched by `display` and `key` (e.g. Name, Code). */
  matchCaptions?: Partial<Record<ImportMatchMode, string>>
  enumValues?: { value: string; caption: string }[]
}

export interface ImportColumn {
  index: number
  header: string
  samples: string[]
  suggested?: string
  suggestedMatch?: ImportMatchMode
  /** The "Errors" column of an errors file (never imported). */
  errorsColumn?: boolean
  duplicate?: boolean
}

export interface ImportLimits {
  maxRows: number
  maxColumns: number
  maxBytes: number
  maxAtomicRows: number
}

/** Upload (201) and inspect (200) response. */
export interface ImportInspection {
  importId: string
  entity: string
  fileName: string
  format: ImportFileFormat
  encoding?: string
  delimiter?: ImportDelimiter
  sheets: string[] | null
  sheet: number
  headerRow: number
  rowCount: number
  columns: ImportColumn[]
  members: ImportMember[]
  matchMember: string | null
  detected: { numberFormat: ImportNumberFormat; dateFormat: ImportDateFormat; ambiguousNumbers: boolean }
  limits: ImportLimits
  expiresAt: string
}

/** Parse settings of `inspect` (absent: keep / detect). */
export interface ImportParseSettings {
  sheet?: number
  headerRow?: number
  delimiter?: ImportDelimiter
  encoding?: string
}

export interface ImportMappingColumn {
  index: number
  member: string | null
  match?: ImportMatchMode
}

export interface ImportOptions {
  numberFormat?: ImportNumberFormat
  dateFormat?: ImportDateFormat
  timeZone?: string
  emptyCells?: 'keep' | 'clear'
  trim?: boolean
}

/** The body of `preview`. */
export interface ImportMapping {
  columns: ImportMappingColumn[]
  options?: ImportOptions
}

export interface ImportCommitRequest {
  mode: ImportCommitMode
  hash: string
  reason?: string
}

export interface ImportSummary {
  total: number
  new: number
  update: number
  unchanged: number
  error: number
  skipped: number
  failed: number
}

export interface ImportWarning {
  code: string
  column?: number
  rows: number
  message: string
}

export interface ImportResultCounts {
  status: 'committed' | 'rolledBack'
  mode: ImportCommitMode
  created: number
  updated: number
  unchanged: number
  failed: number
  skipped: number
  committed: number
}

export interface ImportProgress {
  done: number
  new: number
  update: number
  unchanged: number
  error: number
  committed?: number
}

/** The events of a preview / commit stream (`text/event-stream`). */
export type ImportStreamEvent =
  | { event: 'start'; total: number; batchSize: number; mode: 'preview' | ImportCommitMode }
  | ({ event: 'progress' } & ImportProgress)
  | { event: 'result'; status: 'previewed'; hash: string; summary: ImportSummary; warnings: ImportWarning[] }
  | ({ event: 'result'; summary: ImportSummary; warnings: ImportWarning[] } & ImportResultCounts)
  | { event: 'error'; status: number; code?: string; detail: string; traceId?: string }

export interface ImportRow {
  row: number
  status: ImportRowStatus
  /** The original cell texts, by file column. */
  cells: string[]
  /** Messages by file column index ("" = the whole row). */
  errors?: Record<string, string[]>
}

export interface ImportRowsPage {
  total: number
  columns: { index: number; header: string; member?: string }[]
  rows: ImportRow[]
}

export type ImportJobStatus = 'uploaded' | 'previewed' | 'committing' | 'committed' | 'interrupted'

export interface ImportJob {
  id: string
  entity: string
  fileName: string
  format: ImportFileFormat
  status: ImportJobStatus
  previews: number
  createdAt: string
  expiresAt: string
  hash?: string
  summary?: ImportSummary
  warnings?: ImportWarning[]
  result?: ImportResultCounts
}
