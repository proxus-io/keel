import type { CollectionMeta, EntityMeta, MemberMeta, MetaDocument, Row } from '../api/types'
import { detailMembers, findEntity, isEditable } from '../model'
import { fromFormValue, toFormValues, type FormValue, type FormValues } from './formValues'

// ------------------------------------------------------------------ collections of an entity

/** Collections of an entity whose element entity is known (readable), in display order. */
export const entityCollections = (entity: EntityMeta, meta: MetaDocument | undefined): { collection: CollectionMeta; element: EntityMeta }[] =>
  [...(entity.collections ?? [])]
    .sort((a, b) => a.order - b.order)
    .flatMap((collection) => {
      const element = findEntity(meta, collection.entityId)
      return element ? [{ collection, element }] : []
    })

/** Element count of a collection from the owner's `$counts`, if the server sent it. */
export const collectionCount = (object: Row | null | undefined, name: string): number | undefined => {
  const counts = object?.['$counts']
  if (!counts || typeof counts !== 'object') return undefined
  const n = (counts as Record<string, unknown>)[name]
  return typeof n === 'number' ? n : undefined
}

// ------------------------------------------------------------------ navigation from a nested list ("from" / prefill)

/** URL value of `from`: the owner a create or detail view was opened from ("Inventory.Product/<id>"). */
export const fromParam = (entityId: string, id: string): string => `${entityId}/${id}`

export const parseFrom = (value: unknown): { entityId: string; id: string } | null => {
  if (typeof value !== 'string') return null
  const slash = value.indexOf('/')
  if (slash <= 0 || slash === value.length - 1) return null
  return { entityId: value.slice(0, slash), id: value.slice(slash + 1) }
}

/** Search params of the element create route started from an owner's one-to-many tab: the inverse prefilled, `from` the owner. */
export const childCreateSearch = (collection: CollectionMeta, ownerEntityId: string, ownerId: string): Record<string, string> => ({
  ...(collection.inverse ? { [collection.inverse]: ownerId } : {}),
  from: fromParam(ownerEntityId, ownerId),
})

/**
 * Initial values taken from the URL for a create form: reference members the caller may set on create (e.g. `?ProductId=…`).
 * Everything else in the search (and non-string values) is ignored.
 */
export const prefillFromSearch = (entity: EntityMeta, search: Record<string, unknown> | undefined): Row => {
  const values: Row = {}
  for (const [name, value] of Object.entries(search ?? {})) {
    const member = entity.members.find((m) => m.name === name)
    if (!member?.reference || !isEditable(entity, member, 'create')) continue
    if (typeof value === 'string' && value) values[member.name] = value
    else if (typeof value === 'number') values[member.name] = String(value)
  }
  return values
}

// ------------------------------------------------------------------ aggregated lines (inline grid)

/** Field of a line's form value holding the element key; null for a line not saved yet. */
export const LINE_ID = '$id'

/** One editable line: member form values plus the element key ($id). */
export type LineValues = FormValues & { [LINE_ID]: string | null }

/** Element members shown as grid columns: the detail layout without the key and the inverse reference. */
export const lineMembers = (element: EntityMeta, collection: CollectionMeta): MemberMeta[] =>
  detailMembers(element).filter((m) => !m.isKey && m.name !== collection.inverse)

export const toLineValues = (element: EntityMeta, members: readonly MemberMeta[], row: Row | null): LineValues => ({
  ...toFormValues(members, row),
  [LINE_ID]: row && element.key && row[element.key] !== undefined && row[element.key] !== null ? String(row[element.key]) : null,
})

const same = (a: FormValue | undefined, b: FormValue | undefined) => (a ?? null) === (b ?? null)

export interface LinesBody {
  /** The array sent as "<Collection>": new lines, changed lines (key + changed members), removed lines ({key, $delete}). */
  items: Row[]
  /** For each submitted item, the line's index in the form (-1 for a removed line). Maps "Lines[i]" errors back to rows. */
  rowOf: number[]
}

/**
 * Body of an aggregated collection for the owner's POST/PATCH: new lines without a key (editable members with a value),
 * changed lines with the key and only the changed editable members, removed original lines as `{Key, $delete: true}`.
 * Unchanged lines are not sent. The inverse reference is never sent (the server sets it).
 */
export const linesBody = (
  element: EntityMeta,
  collection: CollectionMeta,
  members: readonly MemberMeta[],
  lines: readonly LineValues[],
  originals: readonly Row[],
): LinesBody => {
  const key = element.key ?? 'Id'
  const items: Row[] = []
  const rowOf: number[] = []
  const byId = new Map(originals.map((row) => [String(row[key]), row]))
  const editable = members.filter((m) => m.name !== collection.inverse && !m.isKey && !m.calculated)
  lines.forEach((line, index) => {
    const id = line[LINE_ID]
    const original = id ? byId.get(id) : undefined
    if (!id || !original) {
      const item: Row = {}
      for (const m of editable) {
        if (!isEditable(element, m, 'create')) continue
        const value = fromFormValue(m, line[m.name])
        if (value !== null) item[m.name] = value
      }
      items.push(item)
      rowOf.push(index)
      return
    }
    const before = toFormValues(members, original)
    const item: Row = {}
    for (const m of editable) {
      if (!isEditable(element, m, 'edit', original) || same(line[m.name], before[m.name])) continue
      item[m.name] = fromFormValue(m, line[m.name])
    }
    if (Object.keys(item).length > 0) {
      items.push({ [key]: id, ...item })
      rowOf.push(index)
    }
  })
  const kept = new Set(lines.map((l) => l[LINE_ID]).filter((id): id is string => !!id))
  for (const row of originals) {
    const id = String(row[key])
    if (kept.has(id)) continue
    items.push({ [key]: id, $delete: true })
    rowOf.push(-1)
  }
  return { items, rowOf }
}

export interface CollectionErrors {
  /** Cell errors: form path ("Lines.3.Quantity") → message. */
  cells: Record<string, string>
  /** Row errors per collection name: line index → messages. */
  rows: Record<string, Record<number, string[]>>
  /** Errors not about a line ("Number", "", or a line that is no longer in the form). */
  rest: Record<string, string[]>
}

const pathPattern = /^([^[\].]+)\[(\d+)\](?:\.(.+))?$/

/**
 * Splits server validation errors of a save with aggregated collections: "Lines[2].Quantity" (a cell), "Lines[2]" (a row),
 * the rest (owner members and object-level messages). The index is the position in the submitted array, mapped back to the
 * form line through `rowOf`; member and collection names match case-insensitively.
 */
export const splitCollectionErrors = (
  errors: Record<string, string[]>,
  submitted: readonly { name: string; members: readonly MemberMeta[]; rowOf: readonly number[] }[],
): CollectionErrors => {
  const result: CollectionErrors = { cells: {}, rows: {}, rest: {} }
  for (const [key, messages] of Object.entries(errors)) {
    if (messages.length === 0) continue
    const match = pathPattern.exec(key)
    const target = match && submitted.find((s) => s.name.toLowerCase() === match[1]!.toLowerCase())
    const row = target ? (target.rowOf[Number(match![2])] ?? -1) : -1
    if (!target || row < 0) {
      result.rest[key] = [...(result.rest[key] ?? []), ...messages]
      continue
    }
    const memberName = match![3]
    const member = memberName ? target.members.find((m) => m.name.toLowerCase() === memberName.toLowerCase()) : undefined
    if (member) {
      result.cells[`${target.name}.${row}.${member.name}`] = messages.join(' ')
    } else {
      const rows = (result.rows[target.name] ??= {})
      rows[row] = [...(rows[row] ?? []), ...messages]
    }
  }
  return result
}

/**
 * Display texts of references prefilled from the owner a create started from (e.g. `{"Product.Name": "Widget"}`), so the lookup
 * shows the owner's display value instead of its key. Used as the create form's `object`.
 */
export const prefillDisplay = (entity: EntityMeta, prefill: Row, owner: EntityMeta | undefined, ownerObject: Row | null | undefined): Row => {
  const result: Row = {}
  if (!owner?.display || !owner.key || !ownerObject) return result
  const text = ownerObject[owner.display]
  const ownerId = ownerObject[owner.key]
  if (text === null || text === undefined || ownerId === null || ownerId === undefined) return result
  for (const m of entity.members) {
    if (m.reference === owner.id && m.lookupPath && prefill[m.name] === String(ownerId)) result[m.lookupPath] = String(text)
  }
  return result
}
