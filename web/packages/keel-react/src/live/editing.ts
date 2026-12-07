/** A detail form that may hold unsaved edits of one object. */
export interface LiveEditor {
  isDirty: () => boolean
  /** Someone else changed (or deleted) the object while this form is dirty: show a banner instead of refetching. */
  onRemoteChange: (op: 'update' | 'delete') => void
}

const editors = new Map<string, Set<LiveEditor>>()
const keyOf = (entityId: string, id: string) => `${entityId}\u0000${id}`

/** Registers an open form (DetailView); returns the unregister function. */
export const registerEditing = (entityId: string, id: string, editor: LiveEditor): (() => void) => {
  const key = keyOf(entityId, id)
  let set = editors.get(key)
  if (!set) editors.set(key, (set = new Set()))
  set.add(editor)
  return () => {
    set.delete(editor)
    if (set.size === 0) editors.delete(key)
  }
}

/** The dirty forms of one object (empty when none is open or all are clean). */
export const dirtyEditors = (entityId: string, id: string): LiveEditor[] =>
  [...(editors.get(keyOf(entityId, id)) ?? [])].filter((e) => e.isDirty())

export const isEditingDirty = (entityId: string, id: string): boolean => dirtyEditors(entityId, id).length > 0
