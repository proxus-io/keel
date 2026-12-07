import type { KeelClient } from '../api/client'
import type { Row } from '../api/types'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { isEmptyValue, mergeActionStates, mergeMemberStates } from './match'
import type {
  ActionExecutedEvent,
  ActionState,
  ClientActionDef,
  ConfirmOptions,
  ControllerActionInfo,
  ControllerContext,
  ControllerDefinition,
  ControllerSnapshot,
  ControllerViewInfo,
  MemberState,
  NotifyOptions,
  ObjectChange,
  SavedEvent,
  ViewController,
} from './types'

/** What the hosting view provides to its controllers (read lazily, so it always sees the latest render). */
export interface ControllerHost {
  getObject: () => Row | null
  getSelection: () => readonly Row[]
  getValue: (member: string) => unknown
  /** Absent in list views (setValue is a no-op there). */
  setValue?: (member: string, value: unknown) => void
  refresh: () => void
  navigate: (path: string) => void
  notify: (options: NotifyOptions) => void
  api: KeelClient
}

interface Active {
  controller: ViewController
  name: string
  ctx: ControllerContext
  cleanup?: () => void
  members: Map<string, MemberState>
  actions: Map<string, ActionState>
  clientActions: Map<string, ClientActionDef>
}

/** Outcome of a cancelable event: `ok` false when a controller cancelled (message shown by the view, if any). */
export interface CancelOutcome {
  ok: boolean
  message?: string
}

const EMPTY: ControllerSnapshot = { members: {}, actions: {}, clientActions: [], selectionAware: false, confirm: null }
const MAX_CHANGE_DEPTH = 16
let instances = 0

const shallowEqual = (a: object | undefined, b: object): boolean => {
  if (!a) return false
  const ka = Object.keys(a)
  return ka.length === Object.keys(b).length && ka.every((k) => (a as Record<string, unknown>)[k] === (b as Record<string, unknown>)[k])
}

const nullHost: ControllerHost = {
  getObject: () => null,
  getSelection: () => [],
  getValue: () => undefined,
  refresh: () => {},
  navigate: () => {},
  notify: () => {},
  api: undefined as unknown as KeelClient,
}

/**
 * The controllers of one view instance: activation / deactivation, the merged state they set (an external store read with
 * useSyncExternalStore: a new snapshot only when something changed) and event dispatch in deterministic order. Pure TypeScript;
 * the React views feed it events from effects and handlers (never during render).
 */
export class ControllerRuntime {
  readonly instanceId = `keel-view-${++instances}`
  private active: Active[] = []
  private host: ControllerHost = nullHost
  private snapshot: ControllerSnapshot = EMPTY
  private readonly listeners = new Set<() => void>()
  private batchDepth = 0
  private pending = false
  private changeDepth = 0
  private pendingConfirm: ControllerSnapshot['confirm'] = null
  private view: ControllerViewInfo | null = null

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): ControllerSnapshot => this.snapshot

  /** Whether any controller is active. */
  get isActive(): boolean {
    return this.active.length > 0
  }

  /** Whether an active controller implements `hook`. */
  handles(hook: keyof ViewController): boolean {
    return this.active.some((a) => typeof a.controller[hook] === 'function')
  }

  setHost(host: ControllerHost): void {
    this.host = host
  }

  /** Activates the definitions in order (factories are called now); a previous activation is deactivated first. */
  activate(view: Omit<ControllerViewInfo, 'instanceId'>, definitions: readonly ControllerDefinition[]): void {
    this.deactivate()
    if (definitions.length === 0) return
    this.view = { ...view, instanceId: this.instanceId }
    this.batch(() => {
      for (const definition of definitions) {
        let controller: ViewController
        try {
          controller = typeof definition === 'function' ? definition() : definition
        } catch (error) {
          console.error('[keel] controller factory failed', error)
          continue
        }
        const entry: Active = {
          controller,
          name: controller.name ?? 'controller',
          ctx: undefined as unknown as ControllerContext,
          members: new Map(),
          actions: new Map(),
          clientActions: new Map(),
        }
        entry.ctx = this.contextFor(entry)
        this.active.push(entry)
        const cleanup = this.call(entry, 'activated', () => controller.activated?.(entry.ctx))
        if (typeof cleanup === 'function') entry.cleanup = cleanup
      }
      this.changed()
    })
  }

  /** Deactivates every controller (cleanups in reverse order), removes all their state and dismisses an open confirmation. */
  deactivate(): void {
    if (this.active.length === 0 && !this.pendingConfirm) return
    const active = this.active
    this.batch(() => {
      for (const entry of [...active].reverse()) if (entry.cleanup) this.call(entry, 'deactivated', entry.cleanup)
      this.active = []
      this.view = null
      const confirm = this.pendingConfirm
      this.pendingConfirm = null
      confirm?.resolve(false)
      this.changed()
    })
  }

  /** A user edit (or ctx.setValue) of a member. */
  objectChanged(change: ObjectChange): void {
    if (Object.is(change.value, change.previous) || !this.handles('objectChanged')) return
    if (this.changeDepth >= MAX_CHANGE_DEPTH) {
      console.warn(`[keel] objectChanged nested more than ${MAX_CHANGE_DEPTH} levels (member ${change.member}); stopped`)
      return
    }
    this.changeDepth++
    try {
      this.dispatch('objectChanged', (c, ctx) => c.objectChanged?.(ctx, change))
    } finally {
      this.changeDepth--
    }
  }

  currentObjectChanged(object: Row | null): void {
    const snapshot = object ? Object.freeze({ ...object }) : null
    this.dispatch('currentObjectChanged', (c, ctx) => c.currentObjectChanged?.(ctx, snapshot))
  }

  selectionChanged(selection: readonly Row[]): void {
    this.dispatch('selectionChanged', (c, ctx) => c.selectionChanged?.(ctx, selection))
  }

  /** Runs `saving` of every controller in order (awaited); stops at the first cancel. */
  async saving(mode: 'create' | 'edit', values: Row): Promise<CancelOutcome> {
    return this.cancelable('saving', (c, ctx, e) => c.saving?.(ctx, { ...e, mode, values: Object.freeze({ ...values }) }))
  }

  saved(e: SavedEvent): void {
    this.dispatch('saved', (c, ctx) => c.saved?.(ctx, e))
  }

  async actionExecuting(action: ControllerActionInfo, targets: readonly Row[], parameters?: Row): Promise<CancelOutcome> {
    return this.cancelable('actionExecuting', (c, ctx, e) => c.actionExecuting?.(ctx, { ...e, action, targets, parameters }))
  }

  actionExecuted(e: ActionExecutedEvent): void {
    this.dispatch('actionExecuted', (c, ctx) => c.actionExecuted?.(ctx, e))
  }

  /** Runs a client action: actionExecuting (may cancel), run, actionExecuted. Resolves with the cancel outcome. */
  async runClientAction(id: string, targets: readonly Row[]): Promise<CancelOutcome> {
    const owner = [...this.active].reverse().find((a) => a.clientActions.has(id))
    const action = owner?.clientActions.get(id)
    if (!owner || !action) return { ok: false }
    const info: ControllerActionInfo = { id, caption: action.caption, source: 'client' }
    const outcome = await this.actionExecuting(info, targets)
    if (!outcome.ok) return outcome
    try {
      await action.run(owner.ctx, targets)
      this.actionExecuted({ action: info, targets })
    } catch (error) {
      console.error(`[keel] client action ${id} failed`, error)
      this.actionExecuted({ action: info, targets, error })
      return { ok: false, message: error instanceof Error ? error.message : String(error) }
    }
    return { ok: true }
  }

  /** Errors for members a controller made required that are empty (hidden members are skipped). */
  requiredErrors(values: Record<string, unknown>): Record<string, string> {
    const errors: Record<string, string> = {}
    for (const [name, state] of Object.entries(this.snapshot.members))
      if (state.required && !state.hidden && isEmptyValue(values[name])) errors[name] = t('validation.required')
    return errors
  }

  private contextFor(entry: Active): ControllerContext {
    const runtime = this
    const owned = () => runtime.active.includes(entry)
    const view = runtime.view as ControllerViewInfo
    return {
      view,
      get object() {
        const object = runtime.host.getObject()
        return object ? Object.freeze({ ...object }) : null
      },
      get selection() {
        return runtime.host.getSelection()
      },
      get api() {
        return runtime.host.api
      },
      getValue: (member) => runtime.host.getValue(member),
      setValue: (member, value) => {
        const set = runtime.host.setValue
        if (!owned() || !set) return
        const previous = runtime.host.getValue(member)
        if (Object.is(previous, value)) return
        runtime.batch(() => {
          set(member, value)
          runtime.objectChanged({ member, value, previous })
        })
      },
      setMemberState: (member, state) => {
        if (owned()) runtime.setState(entry.members, member, state)
      },
      setActionState: (actionId, state) => {
        if (owned()) runtime.setState(entry.actions, actionId, state)
      },
      addAction: (action) => {
        if (!owned()) return () => {}
        entry.clientActions.set(action.id, action)
        runtime.changed()
        return () => {
          if (entry.clientActions.get(action.id) === action && entry.clientActions.delete(action.id)) runtime.changed()
        }
      },
      notify: (message) => runtime.host.notify(typeof message === 'string' ? { message } : message),
      confirm: (message) => runtime.confirm(owned() ? (typeof message === 'string' ? { message } : message) : null),
      navigate: (to) => {
        if (typeof to === 'string') return runtime.host.navigate(to)
        runtime.host.navigate(
          to.id === undefined ? paths.list(to.entity) : to.id === 'new' ? paths.create(to.entity) : paths.detail(to.entity, to.id),
        )
      },
      t: (key, args) => t(key, args),
      refresh: () => runtime.host.refresh(),
    }
  }

  private confirm(options: ConfirmOptions | null): Promise<boolean> {
    if (!options) return Promise.resolve(false)
    // One dialog at a time: a new request dismisses the previous one.
    this.pendingConfirm?.resolve(false)
    return new Promise<boolean>((resolve) => {
      const entry = {
        ...options,
        resolve: (ok: boolean) => {
          if (this.pendingConfirm === entry) {
            this.pendingConfirm = null
            this.changed()
          }
          resolve(ok)
        },
      }
      this.pendingConfirm = entry
      this.changed()
    })
  }

  private setState<S extends object>(map: Map<string, S>, key: string, state: S | null): void {
    const previous = map.get(key)
    if (state === null) {
      if (map.delete(key)) this.changed()
      return
    }
    const next = { ...previous, ...state } as S
    if (shallowEqual(previous, next)) return
    map.set(key, next)
    this.changed()
  }

  private dispatch(hook: keyof ViewController, invoke: (c: ViewController, ctx: ControllerContext) => void): void {
    if (!this.handles(hook)) return
    this.batch(() => {
      for (const entry of [...this.active]) if (this.active.includes(entry)) this.call(entry, hook, () => invoke(entry.controller, entry.ctx))
    })
  }

  private async cancelable(
    hook: 'saving' | 'actionExecuting',
    invoke: (c: ViewController, ctx: ControllerContext, e: { cancel: (message?: string) => void; readonly cancelled: boolean }) => void | Promise<void>,
  ): Promise<CancelOutcome> {
    for (const entry of [...this.active]) {
      if (typeof entry.controller[hook] !== 'function' || !this.active.includes(entry)) continue
      let cancelled = false
      let message: string | undefined
      const e = {
        cancel: (text?: string) => {
          cancelled = true
          message = text
        },
        get cancelled() {
          return cancelled
        },
      }
      try {
        await invoke(entry.controller, entry.ctx, e)
      } catch (error) {
        console.error(`[keel] controller ${entry.name}.${hook} failed`, error)
        return { ok: false, message: error instanceof Error ? error.message : String(error) }
      }
      if (cancelled) return { ok: false, message }
    }
    return { ok: true }
  }

  private call<R>(entry: Active, hook: string, fn: () => R): R | undefined {
    try {
      return this.batch(fn)
    } catch (error) {
      console.error(`[keel] controller ${entry.name}.${hook} failed`, error)
      return undefined
    }
  }

  private batch<R>(fn: () => R): R {
    this.batchDepth++
    try {
      return fn()
    } finally {
      this.batchDepth--
      if (this.batchDepth === 0 && this.pending) {
        this.pending = false
        this.publish()
      }
    }
  }

  private changed(): void {
    if (this.batchDepth > 0) this.pending = true
    else this.publish()
  }

  private publish(): void {
    const memberStates = new Map<string, MemberState[]>()
    const actionStates = new Map<string, ActionState[]>()
    const clientActions = new Map<string, ClientActionDef>()
    for (const entry of this.active) {
      for (const [k, s] of entry.members) memberStates.set(k, [...(memberStates.get(k) ?? []), s])
      for (const [k, s] of entry.actions) actionStates.set(k, [...(actionStates.get(k) ?? []), s])
      // A later controller's action with the same id replaces an earlier one.
      for (const [k, a] of entry.clientActions) clientActions.set(k, a)
    }
    const members: Record<string, MemberState> = {}
    for (const [k, list] of memberStates) {
      const merged = mergeMemberStates(list)
      if (merged) members[k] = merged
    }
    const actions: Record<string, ActionState> = {}
    for (const [k, list] of actionStates) {
      const merged = mergeActionStates(list)
      if (merged) actions[k] = merged
    }
    const sorted = [...clientActions.values()].map((a, i) => ({ a, i })).sort((x, y) => (x.a.order ?? 0) - (y.a.order ?? 0) || x.i - y.i)
    const list = sorted.map((x) => x.a)
    const selectionAware = this.handles('selectionChanged') || list.some((a) => (a.selection ?? 'none') !== 'none')
    this.snapshot = { members, actions, clientActions: list, selectionAware, confirm: this.pendingConfirm }
    for (const listener of [...this.listeners]) listener()
  }
}

/** Whether client action `action` is enabled for the targets (selection rule and controller state). */
export const clientActionReason = (action: ClientActionDef, targets: readonly Row[], state: ActionState | undefined): string | undefined => {
  const selection = action.selection ?? 'none'
  if (selection === 'single' && targets.length !== 1) return t('actions.selectOne')
  if (selection === 'multiple' && targets.length === 0) return t('actions.selectAny')
  if (state?.disabled) return state.reason ?? t('actions.notAvailable')
  return undefined
}
