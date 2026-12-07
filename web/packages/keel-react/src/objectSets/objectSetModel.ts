import type { ObjectSetInfo, ObjectSetStep } from '../api/objectSetsApi'
import { OBJECT_SET_NAME } from '../api/objectSetsApi'
import { emptyGroup, newSet, type FilterGroup } from '../views/list/filterBuilder/filterTree'

/** A set the filter builder can offer: name and caption. */
export interface SetChoice {
  name: string
  caption: string
}

/** Max characters of a set caption (the server's limit). */
export const CAPTION_MAX = 200

/** The sets yielding objects of `entityId`, one per name (the caller's own over shared over code: what `inSet` means), by caption. */
export const setChoices = (sets: readonly ObjectSetInfo[] | undefined, entityId: string): SetChoice[] => {
  const rank = { user: 2, tenant: 1, code: 0 } as const
  const byName = new Map<string, ObjectSetInfo>()
  for (const s of sets ?? []) {
    if (s.targetEntity !== entityId) continue
    const current = byName.get(s.name)
    if (!current || rank[s.scope] > rank[current.scope]) byName.set(s.name, s)
  }
  return [...byName.values()].map((s) => ({ name: s.name, caption: s.caption })).sort((a, b) => a.caption.localeCompare(b.caption))
}

/** `group` with an "In object set" condition added (a new AND group when there is no filter; an OR root is wrapped). */
export const withSet = (group: FilterGroup | null, choice: SetChoice): FilterGroup => {
  const set = newSet(choice.name, choice.caption)
  if (!group) return { ...emptyGroup('and'), children: [set] }
  if (group.op === 'and' && !group.not) return { ...group, children: [...group.children, set] }
  return { ...emptyGroup('and'), children: [group, set] }
}

/** Validation message key of a set name, or null. */
export const nameError = (name: string): 'objectSets.nameInvalid' | null => (OBJECT_SET_NAME.test(name) ? null : 'objectSets.nameInvalid')

/** A name proposal from a caption: words joined in PascalCase, letters and digits only (empty when nothing usable). */
export const suggestName = (caption: string): string => {
  const words = caption.normalize('NFKD').replace(/[̀-ͯ]/g, '').match(/[\p{L}\p{N}]+/gu) ?? []
  const joined = words.map((w) => w.charAt(0).toUpperCase() + w.slice(1)).join('')
  const start = joined.search(/\p{L}/u)
  return start < 0 ? '' : joined.slice(start, start + 80)
}

/** The traversal as text, e.g. `installedIn → documentedBy` (relation end names; captions where the caller's meta has them). */
export const describeTraverse = (steps: readonly ObjectSetStep[], caption: (relation: string) => string | undefined = () => undefined): string =>
  steps.map((s) => caption(s.relation) ?? s.relation).join(' → ')

/** The `?set=` search parameter of a list URL (applied as an "In object set" condition when the list opens). */
export const SET_PARAM = 'set'

/** The list URL search of "open in list". */
export const setSearch = (name: string): string => `?${SET_PARAM}=${encodeURIComponent(name)}`

/** The set named in a location search string, when valid. */
export const setFromSearch = (search: string): string | null => {
  const name = new URLSearchParams(search).get(SET_PARAM)
  return name && OBJECT_SET_NAME.test(name) ? name : null
}


/** Rows of the management page: by the objects' entity caption, then caption; editable sets carry an id. */
export const pageRows = (sets: readonly ObjectSetInfo[] | undefined): ObjectSetInfo[] =>
  [...(sets ?? [])].sort((a, b) => a.targetCaption.localeCompare(b.targetCaption) || a.caption.localeCompare(b.caption) || a.scope.localeCompare(b.scope))

/** Whether the page offers edit / delete (stored sets the caller may change; code sets never). */
export const editable = (set: ObjectSetInfo): set is ObjectSetInfo & { id: string } => set.canEdit && set.scope !== 'code' && set.id !== null

/**
 * The caption fields of an update: a caption entered in `locale` replaces that locale's translation when the set has one, else the
 * default caption.
 */
export const captionUpdate = (set: ObjectSetInfo, locale: string, caption: string): { caption: string; captions: Record<string, string> } =>
  locale in set.captions
    ? { caption: set.defaultCaption, captions: { ...set.captions, [locale]: caption } }
    : { caption, captions: { ...set.captions } }
