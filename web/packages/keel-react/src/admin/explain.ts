import type { ExplainOperation, ExplainRequest, MatrixValue, SecurityMatrix, SecurityMatrixCell } from '../api/types'
import type { MessageKey } from '../i18n/i18n'

/** The operations a matrix cell shows, with their letters (R W C D N H X). */
export const matrixOperations = [
  { op: 'read', letter: 'R' },
  { op: 'write', letter: 'W' },
  { op: 'create', letter: 'C' },
  { op: 'delete', letter: 'D' },
  { op: 'navigate', letter: 'N' },
  { op: 'history', letter: 'H' },
  { op: 'export', letter: 'X' },
] as const satisfies readonly { op: ExplainOperation & keyof SecurityMatrixCell; letter: string }[]

export const explainOperations: readonly ExplainOperation[] = ['read', 'write', 'create', 'delete', 'navigate', 'execute', 'history', 'export']

/** How a matrix value renders: Mantine color (allow green, conditional yellow, members blue, deny red, none gray), label key, strike. */
export const cellStyle = (value: MatrixValue): { color: string; label: MessageKey; strike: boolean } => {
  switch (value) {
    case 'allow':
      return { color: 'green', label: 'security.value.allow', strike: false }
    case 'allowExcept':
      return { color: 'yellow', label: 'security.value.allowExcept', strike: false }
    case 'criteria':
      return { color: 'yellow', label: 'security.value.criteria', strike: false }
    case 'members':
      return { color: 'blue', label: 'security.value.members', strike: false }
    case 'deny':
      return { color: 'red', label: 'security.value.deny', strike: true }
    case 'na':
      return { color: 'dark', label: 'security.value.na', strike: false }
    default:
      return { color: 'gray', label: 'security.value.none', strike: true }
  }
}

/** The roles of a cell: a combined row's role is the known roles joined with "+". */
export const cellRoles = (cell: Pick<SecurityMatrixCell, 'role'>): string[] => cell.role.split('+').filter((r) => r.length > 0)

/** The explain request a matrix-cell click opens (the cell's roles and entity, `read` unless another operation is picked). */
export const requestFromCell = (cell: Pick<SecurityMatrixCell, 'role' | 'entity'>, operation: ExplainOperation = 'read'): ExplainRequest => ({
  roles: cellRoles(cell),
  entityId: cell.entity,
  operation,
})

/** Cells by entity, then role, for the table (missing pairs are absent). */
export const cellIndex = (cells: readonly SecurityMatrixCell[]): Map<string, Map<string, SecurityMatrixCell>> => {
  const index = new Map<string, Map<string, SecurityMatrixCell>>()
  for (const cell of cells) {
    let row = index.get(cell.entity)
    if (!row) index.set(cell.entity, (row = new Map()))
    row.set(cell.role, cell)
  }
  return index
}

/** The matrix columns: every role, then the combined row's role set when one was requested. */
export const matrixColumns = (matrix: SecurityMatrix): { role: string; combined: boolean }[] => [
  ...matrix.roles.map((role) => ({ role, combined: false })),
  ...(matrix.combined && matrix.combined.roles.length > 0 ? [{ role: matrix.combined.roles.join('+'), combined: true }] : []),
]

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/**
 * The request a form state sends: blank optional fields are left out, ids must be GUIDs, the action only with `execute` and the object
 * only with an entity. Returns null when the form is not ready (no role or entity, malformed id).
 */
export const buildExplainRequest = (form: {
  roles: readonly string[]
  entityId: string | null
  operation: ExplainOperation
  userId?: string
  objectId?: string
  member?: string | null
  actionId?: string | null
}): ExplainRequest | null => {
  if (form.roles.length === 0 || !form.entityId) return null
  const userId = form.userId?.trim()
  const objectId = form.objectId?.trim()
  if ((userId && !GUID.test(userId)) || (objectId && !GUID.test(objectId))) return null
  const request: ExplainRequest = { roles: [...form.roles], entityId: form.entityId, operation: form.operation }
  if (userId) request.userId = userId
  if (objectId) request.objectId = objectId
  if (form.member) request.member = form.member
  if (form.operation === 'execute') {
    if (!form.actionId) return null
    request.actionId = form.actionId
  }
  return request
}

/** The `/_keel/security` search of a "Why?" link (`entity`, `object`); unknown or malformed values are dropped. */
export const parseSecuritySearch = (search: Record<string, unknown>): { entity?: string; object?: string; tab?: 'matrix' | 'explain' } => {
  const entity = typeof search.entity === 'string' && search.entity.length > 0 ? search.entity : undefined
  const object = typeof search.object === 'string' && GUID.test(search.object) ? search.object : undefined
  const tab = search.tab === 'explain' || search.tab === 'matrix' ? search.tab : entity ? 'explain' : undefined
  return { entity, object, tab }
}
