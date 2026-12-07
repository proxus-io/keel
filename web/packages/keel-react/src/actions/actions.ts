import { KeelApiError } from '../api/client'
import type { ActionMeta, EntityMeta, MemberMeta, Row, StateMachineMeta, StateMeta } from '../api/types'
import { toFormValues, fromFormValue, type FormValues } from '../schema/formValues'
import { t } from '../i18n/i18n'

/** Per-object list of the server actions the caller may run on it (GET /api/data/{entity}/{id}: permissions + TargetCriteria). */
export const ACTIONS = '$actions'

/** Server actions of an entity (already trimmed to what the caller may run), in declaration order. State machine transitions are
 * excluded: they appear in the state menu ({@link transitionsOf}). */
export const serverActions = (entity: EntityMeta): ActionMeta[] =>
  [...(entity.actions ?? [])].filter((a) => !a.transition).sort((a, b) => a.order - b.order || a.caption.localeCompare(b.caption))

// ------------------------------------------------------------------ state machines

/** The transitions of `machineId` the caller may run, in declaration order. */
export const transitionsOf = (entity: EntityMeta, machineId: string): ActionMeta[] =>
  (entity.actions ?? []).filter((a) => a.transition?.machine === machineId).sort((a, b) => a.order - b.order)

/** The state machines whose state member is readable (meta lists only those). */
export const stateMachinesOf = (entity: EntityMeta): StateMachineMeta[] => entity.stateMachines ?? []

/** The state of `value` (the enum value of a row / object, or an enum name) in `machine`, or undefined. */
export const stateOf = (machine: StateMachineMeta, value: unknown): StateMeta | undefined =>
  typeof value === 'number'
    ? machine.states.find((s) => s.number === value)
    : typeof value === 'string'
      ? machine.states.find((s) => s.value === value)
      : undefined

/**
 * Whether a transition can run on `targets`: at least one target; every target that carries the state member must be in one of the
 * transition's source states; a loaded object carrying `$actions` must list it (the server evaluated the guard). The server re-checks
 * everything on run (failing targets ⇒ 400 `invalidIds`, nothing changes).
 */
export const transitionEnabled = (action: ActionMeta, targets: readonly Row[], machine: StateMachineMeta): boolean => {
  const transition = action.transition
  if (!transition || targets.length === 0) return false
  return targets.every((t) => {
    const value = t[machine.member]
    const state = stateOf(machine, value)
    if (value !== undefined && value !== null && (!state || !transition.from.includes(state.value))) return false
    const allowed = t[ACTIONS]
    return !Array.isArray(allowed) || allowed.includes(action.id)
  })
}

/** Maximum length of a transition / action reason (server: 500 characters after trimming). */
export const MAX_REASON_LENGTH = 500

/** The request of a transition: the target ids and the trimmed reason (omitted when empty). */
export const transitionRequest = (entity: EntityMeta, targets: readonly Row[], reason?: string): { ids: string[]; reason?: string } => {
  const ids = entity.key ? targets.map((t) => String(t[entity.key!])) : []
  const text = reason?.trim()
  return text ? { ids, reason: text } : { ids }
}

/**
 * Whether an action can run on `targets` in the current view:
 * - selection none ⇒ always (targets are ignored); single ⇒ exactly one; multiple ⇒ at least one
 * - a target that carries `$actions` (a loaded object) must list the action (the server evaluated permissions and TargetCriteria);
 *   list rows have no `$actions` — the server checks on run and reports failing targets with `invalidIds`.
 */
export const actionEnabled = (action: ActionMeta, targets: readonly Row[]): boolean => {
  if (action.selection === 'none') return true
  if (action.selection === 'single' ? targets.length !== 1 : targets.length === 0) return false
  return targets.every((t) => {
    const allowed = t[ACTIONS]
    return !Array.isArray(allowed) || allowed.includes(action.id)
  })
}

/** The ids sent for `targets` (none for selection 'none'). */
export const actionIds = (entity: EntityMeta, action: ActionMeta, targets: readonly Row[]): string[] =>
  action.selection === 'none' || !entity.key ? [] : targets.map((t) => String(t[entity.key!]))

/** Groups actions by category for the toolbar: uncategorized actions are buttons, categories become menus. */
export const groupActions = (actions: readonly ActionMeta[]): { buttons: ActionMeta[]; menus: [string, ActionMeta[]][] } => {
  const buttons: ActionMeta[] = []
  const menus = new Map<string, ActionMeta[]>()
  for (const a of actions) {
    if (!a.category || a.kind === 'singleChoice') buttons.push(a)
    else menus.set(a.category, [...(menus.get(a.category) ?? []), a])
  }
  return { buttons, menus: [...menus] }
}

/** A pseudo entity for the popup form of a parameters object (editors and zod schemas work on entity metadata). */
export const parametersEntity = (action: ActionMeta): EntityMeta | null => {
  const p = action.parameters
  if (!p) return null
  return {
    id: p.id,
    name: p.id.slice(p.id.lastIndexOf('.') + 1),
    module: p.id.slice(0, Math.max(0, p.id.indexOf('.'))),
    caption: p.caption,
    kind: 'entity',
    key: null,
    display: null,
    navigationGroup: '',
    operations: { read: true, write: true, create: true, delete: false, navigate: false },
    members: p.members.map((m) => ({ ...m, canRead: true, canWrite: true, canCreate: true, readOnly: false, isKey: false })),
    listView: { id: `${p.id}_Popup`, columns: [] },
    detailView: { id: `${p.id}_Popup`, items: p.members.map((m) => m.id) },
  }
}

/** Initial popup values: the parameters class's initializer values. */
export const parameterDefaults = (action: ActionMeta): FormValues => {
  const members = action.parameters?.members ?? []
  const object: Row = {}
  for (const m of members) object[m.name] = m.default ?? null
  return toFormValues(members, object)
}

/** The `parameters` JSON of a popup: every member (empty optional values as null). */
export const parametersBody = (members: readonly MemberMeta[], values: FormValues): Row => {
  const body: Row = {}
  for (const m of members) body[m.name] = fromFormValue(m, values[m.name])
  return body
}

/** Validation errors of a 400 problem: messages per member (known to the form) and the rest as object-level messages. */
export const splitErrors = (
  error: unknown,
  members: readonly MemberMeta[],
): { fields: Record<string, string>; general: string[] } => {
  if (!(error instanceof KeelApiError) || error.status !== 400) return { fields: {}, general: [] }
  return splitErrorRecord(error.fieldErrors, members)
}

/** Like {@link splitErrors}, for an already extracted `errors` record (member name → messages). */
export const splitErrorRecord = (
  errors: Record<string, string[]>,
  members: readonly MemberMeta[],
): { fields: Record<string, string>; general: string[] } => {
  const fields: Record<string, string> = {}
  const general: string[] = []
  for (const [key, messages] of Object.entries(errors)) {
    const member = members.find((m) => m.name === key || m.name.toLowerCase() === key.toLowerCase())
    if (member && messages.length > 0) fields[member.name] = messages.join(' ')
    else general.push(...messages)
  }
  return { fields, general }
}

/** Text for a failed run: the problem detail plus how many targets failed the action's criteria (400 invalidIds). */
export const actionErrorMessage = (error: unknown): string => {
  if (!(error instanceof KeelApiError)) return error instanceof Error ? error.message : String(error)
  const invalid = error.problem?.invalidIds?.length ?? 0
  if (invalid > 0) return t(invalid === 1 ? 'actions.notApplicableOne' : 'actions.notApplicable', { message: error.message, count: invalid })
  const general = error.fieldErrors['']
  return general?.length ? general.join(' ') : error.message
}

// ------------------------------------------------------------------ grid selection

/**
 * Next selection after a click on row `key` (at `index` of `order`):
 * plain click toggles one row and sets the anchor; Shift+click selects the range between the anchor and the row
 * (adding to the selection, like file managers).
 */
export const toggleSelection = (
  selected: ReadonlySet<string>,
  order: readonly string[],
  key: string,
  anchor: string | null,
  shift: boolean,
): { selected: Set<string>; anchor: string } => {
  const next = new Set(selected)
  const from = anchor === null ? -1 : order.indexOf(anchor)
  const to = order.indexOf(key)
  if (shift && from >= 0 && to >= 0) {
    const [lo, hi] = from < to ? [from, to] : [to, from]
    for (let i = lo; i <= hi; i++) next.add(order[i]!)
    return { selected: next, anchor: anchor! }
  }
  if (next.has(key)) next.delete(key)
  else next.add(key)
  return { selected: next, anchor: key }
}

/** Header checkbox: selects every loaded row, or clears when all loaded rows are selected. */
export const toggleAll = (selected: ReadonlySet<string>, order: readonly string[]): Set<string> =>
  order.length > 0 && order.every((k) => selected.has(k)) ? new Set() : new Set(order)

/** Drops selected keys that are no longer loaded (after a refresh or a filter change). */
export const pruneSelection = (selected: ReadonlySet<string>, order: readonly string[]): Set<string> => {
  const loaded = new Set(order)
  return new Set([...selected].filter((k) => loaded.has(k)))
}
