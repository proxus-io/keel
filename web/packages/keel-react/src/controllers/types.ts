import type { ReactNode } from 'react'
import type { KeelClient } from '../api/client'
import type { ActionResult, EntityMeta, Row } from '../api/types'
import type { MessageArgs } from '../i18n/i18n'

/**
 * View controllers (XAF ViewController parity on the client): code that activates for matching views and reacts to the view's
 * lifecycle, object / field changes, selection, saves and actions. Controllers only change the UI: the server still enforces
 * permissions, validation and action criteria.
 */
export type ControllerViewKind = 'detail' | 'list'

/** The view a controller is activated for (one per mounted view instance). */
export interface ControllerViewInfo {
  /** Unique per mounted view instance (a tab, drawer or split pane each get their own). */
  instanceId: string
  kind: ControllerViewKind
  /** Full id of the shown view (a named view's id, else the entity's default list / detail view id). */
  id: string
  entity: EntityMeta
  /** Detail views: create or edit form. */
  mode?: 'create' | 'edit'
  /** List views: a collection list inside a detail view. */
  nested?: boolean
}

/** Which views a controller activates for; every given condition must hold. No target (or `{}`) = every list and detail view. */
export interface ControllerTarget {
  /** Entity id(s) ("Demo.Ticket") or entity name(s) ("Ticket"). */
  entity?: string | readonly string[]
  /** View kind (default 'any'). */
  view?: ControllerViewKind | 'any'
  /** Full view id, e.g. "Demo.Ticket.DetailView" or a named view's "Demo.Book.Showcase.DetailView". */
  viewId?: string
  /** Extra condition on the view (entity metadata, mode, nested). */
  when?: (view: ControllerViewInfo) => boolean
  /** Activation / event order: lower first, ties in registration order (default 0). */
  order?: number
}

/** UI restrictions a controller puts on a member (detail fields; in lists `hidden` hides the column). Only `true` restricts. */
export interface MemberState {
  hidden?: boolean
  readOnly?: boolean
  required?: boolean
  /** Field label (the last controller in order that sets one wins). */
  caption?: string
}

/** UI restrictions on an action (server, transition, standard `keel.save|new|delete|refresh` or client action id). */
export interface ActionState {
  hidden?: boolean
  disabled?: boolean
  /** Tooltip of a disabled action. */
  reason?: string
}

export type ClientActionTarget = 'toolbar' | 'actionBar' | 'menu'

/** A client-side action contributed by a controller (exists while the controller is active). */
export interface ClientActionDef {
  id: string
  caption: string
  /** A Tabler icon name of the server action icon set ("check", "flag", …) or any element. */
  icon?: string | ReactNode
  /** Where it renders: the view's action bar (default), the list toolbar / detail header row, or the action bar's "More" menu. */
  target?: ClientActionTarget
  /** Targets needed: 'none' (default) always enabled, 'single' exactly one, 'multiple' at least one. */
  selection?: 'none' | 'single' | 'multiple'
  order?: number
  /** Runs with the targets: the loaded object (detail, edit mode) or the selected rows (list). */
  run: (ctx: ControllerContext, targets: readonly Row[]) => void | Promise<void>
}

export interface NotifyOptions {
  message: string
  title?: string
  color?: string
}

export interface ConfirmOptions {
  message: string
  title?: string
  confirmLabel?: string
  cancelLabel?: string
}

/** What a controller can see and do; every state it sets is removed when it deactivates. */
export interface ControllerContext {
  readonly view: ControllerViewInfo
  /** Detail: the current form values over the loaded object (read-only snapshot); list: the single selected row; else null. */
  readonly object: Readonly<Row> | null
  /** List: the selected rows; detail: the loaded object (edit mode) or nothing. */
  readonly selection: readonly Row[]
  /** A form value (detail; form representation: enums as numbers, dates as "YYYY-MM-DD"). */
  getValue: (member: string) => unknown
  /** Sets a form value like a user edit (dirty tracking, validation, unsaved-changes guard; fires objectChanged). Detail only. */
  setValue: (member: string, value: unknown) => void
  /** Merges this controller's restrictions of a member; null clears them. */
  setMemberState: (member: string, state: MemberState | null) => void
  /** Merges this controller's restrictions of an action; null clears them. */
  setActionState: (actionId: string, state: ActionState | null) => void
  /** Adds a client action (replaces one with the same id); returns a function that removes it. */
  addAction: (action: ClientActionDef) => () => void
  notify: (message: string | NotifyOptions) => void
  /** Asks the user (modal dialog); resolves false when dismissed or when the view closes. */
  confirm: (message: string | ConfirmOptions) => Promise<boolean>
  /** Navigates to a path or to an entity's list (no id) / object (id) / create form (id 'new'). */
  navigate: (to: string | { entity: string; id?: string }) => void
  readonly api: KeelClient
  t: (key: string, args?: MessageArgs) => string
  /** Reloads the view's data (detail: object and lines; list: rows). */
  refresh: () => void
}

/** A cancelable event: `cancel(message)` stops the save / action; the message is shown to the user. */
export interface CancelableEvent {
  cancel: (message?: string) => void
  readonly cancelled: boolean
}

export interface ObjectChange {
  member: string
  value: unknown
  previous: unknown
}

export interface SavingEvent extends CancelableEvent {
  mode: 'create' | 'edit'
  /** The values about to be validated and saved; change them with `ctx.setValue`. */
  values: Readonly<Row>
}

export interface SavedEvent {
  mode: 'create' | 'edit'
  /** The saved object as returned by the server. */
  object: Row
}

export interface ControllerActionInfo {
  id: string
  caption: string
  source: 'server' | 'transition' | 'client'
}

export interface ActionExecutingEvent extends CancelableEvent {
  action: ControllerActionInfo
  targets: readonly Row[]
  parameters?: Row
}

export interface ActionExecutedEvent {
  action: ControllerActionInfo
  targets: readonly Row[]
  result?: ActionResult
  /** Set when the action failed. */
  error?: unknown
}

/**
 * A view controller. Every hook is optional and called outside render. `activated` may return a cleanup (= Deactivated).
 * `saving` and `actionExecuting` may be async (e.g. `await ctx.confirm(...)`); throwing cancels with the error's message.
 */
export interface ViewController {
  /** Shown in error logs. */
  name?: string
  activated?: (ctx: ControllerContext) => void | (() => void)
  /** A member changed by the user or by `ctx.setValue` (detail; never on load / reset). */
  objectChanged?: (ctx: ControllerContext, change: ObjectChange) => void
  /** Detail: the object was loaded or switched (create form: its defaults); list: the single selected row changed. */
  currentObjectChanged?: (ctx: ControllerContext, object: Readonly<Row> | null) => void
  selectionChanged?: (ctx: ControllerContext, selection: readonly Row[]) => void
  saving?: (ctx: ControllerContext, e: SavingEvent) => void | Promise<void>
  saved?: (ctx: ControllerContext, e: SavedEvent) => void
  actionExecuting?: (ctx: ControllerContext, e: ActionExecutingEvent) => void | Promise<void>
  actionExecuted?: (ctx: ControllerContext, e: ActionExecutedEvent) => void
}

/** A controller object (shared by every view it activates for) or a factory called once per activation (per-view state). */
export type ControllerDefinition = ViewController | (() => ViewController)

/** Merged state of every active controller of a view (immutable; a new object on each change). */
export interface ControllerSnapshot {
  members: Readonly<Record<string, MemberState>>
  actions: Readonly<Record<string, ActionState>>
  clientActions: readonly ClientActionDef[]
  /** Lists: an active controller needs row selection (selectionChanged, or a client action that takes targets). */
  selectionAware: boolean
  confirm: (ConfirmOptions & { resolve: (ok: boolean) => void }) | null
}
