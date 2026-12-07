import type { BulkMode, BulkRequest, BulkResult } from '../../api/bulkTypes'
import type { Criteria } from '../../api/criteriaTypes'
import type { EntityMeta, MemberMeta } from '../../api/types'
import { emptyFormValue, fromFormValue, type FormValue } from '../../schema/formValues'

/** Bulk edit is offered: a regular entity whose meta grants it (permitted, not view-as) and that has a key. */
export const canBulkEdit = (entity: EntityMeta): boolean => entity.kind === 'entity' && !!entity.key && entity.operations.bulkEdit === true

/** Bulk delete is offered (Delete permission plus the bulk capability). */
export const canBulkDelete = (entity: EntityMeta): boolean => entity.kind === 'entity' && !!entity.key && entity.operations.bulkDelete === true

/** The members a bulk edit may set, in member order (the server marks them `bulkEdit`). */
export const bulkMembers = (entity: EntityMeta): MemberMeta[] =>
  entity.members.filter((m) => m.bulkEdit === true).sort((a, b) => a.order - b.order)

/** "Clear" is offered for members that accept an empty value. */
export const canClear = (member: MemberMeta): boolean => member.nullable && !member.required

/** One member being changed: its form value, or cleared. */
export interface BulkField {
  member: string
  value: FormValue
  clear: boolean
}

export const newField = (member: MemberMeta): BulkField => ({ member: member.name, value: emptyFormValue(member), clear: false })

export interface BulkDraft {
  op: 'edit' | 'delete'
  /** The selected rows, or every row matching `filter` (re-evaluated and capped by the server). */
  scope: 'selected' | 'all'
  ids: readonly string[]
  filter: Criteria | null
  fields: readonly BulkField[]
  mode: BulkMode
  reason: string
}

/** The request body of a draft (values converted like a PATCH body; a cleared member is sent as null). */
export const bulkRequest = (entity: EntityMeta, draft: BulkDraft, dryRun: boolean): BulkRequest => {
  const request: BulkRequest =
    draft.scope === 'all' ? { all: true, ...(draft.filter ? { filter: draft.filter } : {}) } : { ids: [...draft.ids] }
  if (draft.op === 'delete') request.delete = true
  else {
    const set: Record<string, unknown> = {}
    for (const f of draft.fields) {
      const member = entity.members.find((m) => m.name === f.member)
      if (member) set[member.name] = f.clear ? null : fromFormValue(member, f.value)
    }
    request.set = set
  }
  request.mode = draft.mode
  if (dryRun) request.dryRun = true
  const reason = draft.reason.trim()
  if (reason) request.reason = reason
  return request
}

/** A draft can be sent: rows selected and (edit) at least one member chosen. */
export const canSend = (draft: BulkDraft): boolean =>
  (draft.scope === 'all' || draft.ids.length > 0) && (draft.op === 'delete' || draft.fields.length > 0)

/** Rows the result reports as not changed because they failed (validation, logic, concurrency). */
export const problemCount = (result: BulkResult): number => result.failed + result.stale

/** Rows that were (or in a preview would be) changed. */
export const changedCount = (result: BulkResult): number => (result.updated ?? 0) + (result.deleted ?? 0)
