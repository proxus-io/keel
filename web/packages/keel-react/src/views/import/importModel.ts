import { errorMessage, KeelApiError } from '../../api/client'
import type {
  ImportCommitMode,
  ImportDateFormat,
  ImportInspection,
  ImportMapping,
  ImportMatchMode,
  ImportMember,
  ImportNumberFormat,
  ImportProgress,
  ImportRow,
  ImportSummary,
} from '../../api/importTypes'
import { t, type MessageKey } from '../../i18n/i18n'

/** The wizard's choice for one file column: a member (null = do not import) and, for references, how cells are matched. */
export interface ColumnChoice {
  member: string | null
  match?: ImportMatchMode
}

export interface MappingState {
  columns: Record<number, ColumnChoice>
  numberFormat: ImportNumberFormat
  dateFormat: ImportDateFormat
  timeZone: string | undefined
  emptyCells: 'keep' | 'clear'
}

const findMember = (inspection: ImportInspection, name: string | null | undefined): ImportMember | undefined =>
  name ? inspection.members.find((m) => m.name === name) : undefined

/** The default match mode of a reference member: the suggestion when allowed, else the first mode the caller may use. */
const defaultMatch = (member: ImportMember | undefined, suggested?: ImportMatchMode): ImportMatchMode | undefined => {
  if (!member?.reference) return undefined
  const modes = member.matchModes ?? []
  return suggested && modes.includes(suggested) ? suggested : modes[0]
}

/** The server's suggestions (header names and captions in every locale), minus the errors column and duplicate headers. */
export const initialMapping = (inspection: ImportInspection, timeZone?: string): MappingState => {
  const columns: Record<number, ColumnChoice> = {}
  const used = new Set<string>()
  for (const c of inspection.columns) {
    const member = c.errorsColumn || c.duplicate ? undefined : findMember(inspection, c.suggested)
    if (member && !used.has(member.name)) {
      used.add(member.name)
      columns[c.index] = { member: member.name, match: defaultMatch(member, c.suggestedMatch) }
    } else columns[c.index] = { member: null }
  }
  return {
    columns,
    numberFormat: inspection.detected.numberFormat,
    dateFormat: inspection.detected.dateFormat,
    timeZone,
    emptyCells: 'keep',
  }
}

/** Maps a column to a member (or none); a member already used by another column moves to this one. */
export const applyChoice = (state: MappingState, inspection: ImportInspection, index: number, memberName: string | null): MappingState => {
  const columns: Record<number, ColumnChoice> = {}
  for (const [key, choice] of Object.entries(state.columns))
    columns[Number(key)] = memberName && choice.member === memberName ? { member: null } : choice
  columns[index] = { member: memberName, match: defaultMatch(findMember(inspection, memberName)) }
  return { ...state, columns }
}

export const applyMatch = (state: MappingState, index: number, match: ImportMatchMode): MappingState => ({
  ...state,
  columns: { ...state.columns, [index]: { ...(state.columns[index] ?? { member: null }), match } },
})

/** The preview request body: every file column (unmapped ones as null) and the options. */
export const mappingRequest = (state: MappingState): ImportMapping => ({
  columns: Object.entries(state.columns)
    .map(([index, c]) => ({ index: Number(index), member: c.member, ...(c.member && c.match ? { match: c.match } : {}) }))
    .sort((a, b) => a.index - b.index),
  options: {
    numberFormat: state.numberFormat,
    dateFormat: state.dateFormat,
    ...(state.timeZone ? { timeZone: state.timeZone } : {}),
    emptyCells: state.emptyCells,
  },
})

export const mappedMembers = (state: MappingState): Set<string> =>
  new Set(Object.values(state.columns).flatMap((c) => (c.member ? [c.member] : [])))

/** Required members a new row needs that no column maps (a warning: rows that create objects will fail). */
export const requiredMissing = (state: MappingState, inspection: ImportInspection): ImportMember[] => {
  const mapped = mappedMembers(state)
  return inspection.members.filter((m) => m.required && m.create && !mapped.has(m.name))
}

/** The match column in use: a mapped key or [ImportKey] member. */
export const matchColumn = (state: MappingState, inspection: ImportInspection): ImportMember | undefined => {
  const mapped = mappedMembers(state)
  return inspection.members.find((m) => m.match && !m.isKey && mapped.has(m.name)) ?? inspection.members.find((m) => m.isKey && mapped.has(m.name))
}

export const canPreview = (state: MappingState): boolean => Object.values(state.columns).some((c) => c.member !== null)

/** Rows a commit would write: new and changed rows (unchanged rows are not written). */
export const writableRows = (summary: ImportSummary): number => summary.new + summary.update

/** Whether a commit mode is possible: validOnly needs a row to write; allOrNothing needs every row valid and at most maxAtomicRows. */
export const canCommit = (mode: ImportCommitMode, summary: ImportSummary, maxAtomicRows: number): boolean =>
  mode === 'validOnly'
    ? writableRows(summary) > 0
    : summary.error === 0 && summary.failed === 0 && summary.total <= maxAtomicRows && writableRows(summary) > 0

export const allOrNothingBlocked = (summary: ImportSummary, maxAtomicRows: number): boolean =>
  summary.error > 0 || summary.failed > 0 || summary.total > maxAtomicRows

export const progressPercent = (progress: ImportProgress | null, total: number): number =>
  !progress || total <= 0 ? 0 : Math.min(100, Math.round((progress.done / total) * 100))

const codeKeys: Record<string, MessageKey> = {
  'import.previewStale': 'import.stale',
  'import.previewRequired': 'import.stale',
  'import.busy': 'import.busy',
  'import.concurrent': 'import.busy',
}

/** The message of a failed import call: stale previews and busy runs get the wizard's own texts, the rest the server's detail. */
export const problemMessage = (error: unknown): string => {
  if (error instanceof KeelApiError) {
    const key = error.problem?.code ? codeKeys[error.problem.code] : undefined
    if (key) return t(key)
    if (error.status === 429) return t('import.busy')
  }
  return errorMessage(error)
}

/** Is the failure a stale preview (the data or mapping changed): the wizard offers to preview again. */
export const isStale = (error: unknown): boolean =>
  error instanceof KeelApiError && (error.problem?.code === 'import.previewStale' || error.problem?.code === 'import.previewRequired')

/** Messages of one cell (by file column index) and of the whole row (""). */
export const cellErrors = (row: ImportRow, column: number): string[] => row.errors?.[String(column)] ?? []
export const rowErrors = (row: ImportRow): string[] => row.errors?.[''] ?? []

export const statusColor = (status: string): string =>
  ({ new: 'teal', update: 'blue', unchanged: 'gray', error: 'red', failed: 'red', skipped: 'yellow' })[status] ?? 'gray'

/** Human file size (the limits text). */
export const formatBytes = (bytes: number): string =>
  bytes >= 1024 * 1024 ? `${Math.round(bytes / (1024 * 1024))} MB` : bytes >= 1024 ? `${Math.round(bytes / 1024)} KB` : `${bytes} B`
