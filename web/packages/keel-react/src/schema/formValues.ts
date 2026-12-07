import type { EntityMeta, MemberMeta, Row } from '../api/types'
import { isEditable, type FormMode } from '../model'

/**
 * Form representation of member values (what editors bind to), and the conversion to / from the wire format:
 * - string, guid → string ('' means null for nullable members; references hold the target key)
 * - int32/int64/decimal/double → number | null
 * - boolean → boolean (nullable: boolean | null), enum → number | null
 * - date → "YYYY-MM-DD" | null, dateTime → ISO-8601 string | null
 * - json → pretty JSON text ('' means null)
 */
export type FormValue = string | number | boolean | null
export type FormValues = Record<string, FormValue>

export const emptyFormValue = (member: MemberMeta): FormValue => {
  switch (member.dataType) {
    case 'string':
    case 'json':
      return ''
    case 'boolean':
      return member.nullable ? null : false
    case 'int32':
    case 'int64':
    case 'decimal':
    case 'double':
      return member.nullable ? null : 0
    case 'enum':
      return member.nullable ? null : (member.enumValues?.[0]?.value ?? 0)
    default:
      return null
  }
}

export const toFormValue = (member: MemberMeta, value: unknown): FormValue => {
  if (value === undefined || value === null) return emptyFormValue(member)
  switch (member.dataType) {
    case 'json':
      return typeof value === 'string' ? value : JSON.stringify(value, null, 2)
    case 'int32':
    case 'int64':
    case 'decimal':
    case 'double':
    case 'enum':
      return typeof value === 'number' ? value : Number(value)
    case 'boolean':
      return Boolean(value)
    default:
      return String(value)
  }
}

export const toFormValues = (members: readonly MemberMeta[], object: Row | null | undefined): FormValues => {
  const values: FormValues = {}
  for (const m of members) values[m.name] = toFormValue(m, object?.[m.name])
  return values
}

/** Converts a form value to the JSON body value (throws on invalid JSON text; the zod schema reports it first). */
export const fromFormValue = (member: MemberMeta, value: FormValue | undefined): unknown => {
  if (value === undefined || value === null) return null
  switch (member.dataType) {
    case 'string':
      return value === '' && member.nullable ? null : value
    case 'json':
      return value === '' ? null : JSON.parse(String(value))
    case 'guid':
    case 'date':
    case 'dateTime':
      return value === '' ? null : value
    default:
      return value
  }
}

/** PATCH body: only the dirty, editable members (the server rejects re-sent unchanged references the caller cannot read). */
export const patchBody = (
  entity: EntityMeta,
  members: readonly MemberMeta[],
  values: FormValues,
  dirty: Partial<Record<string, unknown>>,
): Row => {
  const body: Row = {}
  for (const m of members) {
    if (!dirty[m.name] || !isEditable(entity, m, 'edit')) continue
    body[m.name] = fromFormValue(m, values[m.name])
  }
  return body
}

/**
 * POST body: editable members with a value (empty optional values are left out so server defaults apply), plus
 * caller-supplied defaults for creatable members the form does not show (e.g. OwnerId = current user).
 */
export const createBody = (
  entity: EntityMeta,
  members: readonly MemberMeta[],
  values: FormValues,
  defaults: Row = {},
): Row => {
  const body: Row = {}
  for (const [name, value] of Object.entries(defaults)) {
    const member = entity.members.find((m) => m.name === name)
    if (member && isEditable(entity, member, 'create')) body[name] = value
  }
  for (const m of members) {
    if (!isEditable(entity, m, 'create')) continue
    const value = fromFormValue(m, values[m.name])
    if (value !== null) body[m.name] = value
  }
  return body
}

export type { FormMode }
