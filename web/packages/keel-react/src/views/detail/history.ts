import type { EntityMeta, HistoryChange, HistoryEntry, HistoryPage, MetaDocument } from '../../api/types'
import { formatValue, shortGuid } from '../../format'
import { findEntity, memberByName } from '../../model'
import { t } from '../../i18n/i18n'

/** A history change ready to display. */
export interface HistoryLine {
  key: string
  label: string
  /** Old and new display texts (undefined: not part of this change, e.g. a create has no old value). */
  old?: string
  new?: string
  /** `[Sensitive]` member: changed, value hidden. */
  masked?: boolean
  /** Link / unlink: display texts of the readable targets. */
  targets?: string[]
  /** `[UserReference]` member: the raw user ids of `old` / `new` (rendered as names; null = empty). */
  userIds?: { old?: string | null; new?: string | null }
}

/** Display text of a history operation in the current UI locale. */
export const opLabel: Record<HistoryEntry['op'], string> = {
  get create() {
    return t('history.create')
  },
  get update() {
    return t('history.update')
  },
  get delete() {
    return t('history.delete')
  },
  get link() {
    return t('history.link')
  },
  get unlink() {
    return t('history.unlink')
  },
  get action() {
    return t('history.action')
  },
}

type References = HistoryPage['references']

/** Caption of a referenced object: its display text when the server sent one (readable target), else a short id. */
const referenceText = (references: References, entityId: string | undefined, id: string): string => {
  const caption = entityId ? references[entityId]?.[id] : undefined
  return caption ?? shortGuid(id)
}

const valueText = (value: unknown, entity: EntityMeta | undefined, memberName: string, references: References): string => {
  if (value === null || value === undefined || value === '') return t('common.empty')
  const member = entity ? memberByName(entity, memberName) : undefined
  if (!member) return typeof value === 'string' ? value : JSON.stringify(value)
  if (member.reference && typeof value === 'string') return referenceText(references, member.reference, value)
  return formatValue(value, member.dataType, member)
}

/**
 * Display lines of one entry for the owner `entity`: member captions from meta (the part's entity for changes of aggregated parts),
 * reference values as captions of readable targets, masked sensitive members, link targets by caption.
 */
export const historyLines = (entry: HistoryEntry, entity: EntityMeta, meta: MetaDocument | undefined, references: References): HistoryLine[] => {
  const changed = entry.entityId === entity.id ? entity : findEntity(meta, entry.entityId)
  return entry.changes.map((c: HistoryChange, i): HistoryLine => {
    if (c.attachment !== undefined) {
      return { key: `${i}:$attachment`, label: t(c.added ? 'attachments.historyAdded' : 'attachments.historyRemoved'), targets: [c.attachment] }
    }
    if (c.collection) {
      const collection = changed?.collections?.find((x) => x.name === c.collection)
      return {
        key: `${i}:${c.collection}`,
        label: collection?.caption ?? c.collection,
        targets: (c.ids ?? []).map((id) => referenceText(references, collection?.entityId, id)),
      }
    }
    const name = c.member ?? ''
    const label = (changed ? memberByName(changed, name)?.caption : undefined) ?? name
    if (c.masked) return { key: `${i}:${name}`, label, masked: true }
    const userRef = changed && memberByName(changed, name)?.editorAlias === 'user'
    const userId = (v: unknown) => (typeof v === 'string' && v ? v : null)
    return {
      ...(userRef ? { userIds: { ...('old' in c ? { old: userId(c.old) } : {}), ...('new' in c ? { new: userId(c.new) } : {}) } } : {}),
      key: `${i}:${name}`,
      label,
      ...('old' in c ? { old: valueText(c.old, changed, name, references) } : {}),
      ...('new' in c ? { new: valueText(c.new, changed, name, references) } : {}),
    }
  })
}

/** Caption of an action entry's action (e.g. a state machine transition "Order") from meta; the id when the caller cannot run it. */
export const actionCaption = (actionId: string, entity: EntityMeta): string =>
  entity.actions?.find((a) => a.id === actionId)?.caption ?? actionId

/** Caption of the changed object when it is an aggregated part of the shown object (e.g. "Purchase Order Line"). */
export const partCaption = (entry: HistoryEntry, entity: EntityMeta, meta: MetaDocument | undefined): string | null =>
  entry.entityId === entity.id ? null : (findEntity(meta, entry.entityId)?.caption ?? entry.entityId)

/** Merges the pages of an infinite history query. */
export const mergePages = (pages: readonly HistoryPage[]): { entries: HistoryEntry[]; references: References } => {
  const references: References = {}
  for (const page of pages)
    for (const [entityId, map] of Object.entries(page.references)) references[entityId] = { ...references[entityId], ...map }
  return { entries: pages.flatMap((p) => p.entries), references }
}
