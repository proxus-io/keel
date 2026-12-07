import { createFormControl } from 'react-hook-form'
import { describe, expect, it, vi } from 'vitest'
import type { KeelClient } from '../src/api/client'
import type { EntityMeta, Row } from '../src/api/types'
import { effectiveField, matchesTarget, mergeActionStates, mergeMemberStates, restrictEffect } from '../src/controllers/match'
import { clientActionReason, ControllerRuntime, type ControllerHost } from '../src/controllers/runtime'
import type { ControllerContext, ControllerViewInfo, ViewController } from '../src/controllers/types'
import { detailHost, watchObjectChanges, withControllerRequired } from '../src/controllers/useDetailControllers'
import { controllerHiddenColumns, withoutForced } from '../src/controllers/useListControllers'
import { KeelRegistry } from '../src/registry/registry'
import { listColumns } from '../src/model'
import { product } from './fixtures'

const view = (over: Partial<Omit<ControllerViewInfo, 'instanceId'>> = {}): Omit<ControllerViewInfo, 'instanceId'> => ({
  kind: 'detail',
  id: product.detailView.id,
  entity: product,
  mode: 'edit',
  ...over,
})

const host = (over: Partial<ControllerHost> = {}): ControllerHost => ({
  getObject: () => null,
  getSelection: () => [],
  getValue: () => undefined,
  refresh: () => {},
  navigate: () => {},
  notify: () => {},
  api: {} as KeelClient,
  ...over,
})

const runtimeWith = (controllers: ViewController[], h: ControllerHost = host(), v = view()) => {
  const runtime = new ControllerRuntime()
  runtime.setHost(h)
  runtime.activate(v, controllers)
  return runtime
}

describe('registry.registerController matching', () => {
  const other: EntityMeta = { ...product, id: 'Inventory.Category', name: 'Category' }
  const ids = (registry: KeelRegistry, v: Omit<ControllerViewInfo, 'instanceId'>) =>
    registry.controllersFor(v).map((c) => (typeof c === 'function' ? c() : c).name)

  it('matches global, entity (id, name, list), kind, view id and when', () => {
    const registry = new KeelRegistry()
      .registerController({ name: 'global' })
      .registerController({ entity: product.id }, { name: 'byId' })
      .registerController({ entity: ['Category', 'Product'] }, { name: 'byNames' })
      .registerController({ view: 'list' }, { name: 'lists' })
      .registerController({ view: 'detail', viewId: product.detailView.id }, { name: 'byViewId' })
      .registerController({ when: (v) => v.mode === 'create' }, { name: 'createOnly' })
    expect(ids(registry, view())).toEqual(['global', 'byId', 'byNames', 'byViewId'])
    expect(ids(registry, view({ kind: 'list', id: product.listView.id, mode: undefined }))).toEqual(['global', 'byId', 'byNames', 'lists'])
    expect(ids(registry, view({ entity: other, id: 'Inventory.Category.DetailView', mode: 'create' }))).toEqual(['global', 'byNames', 'createOnly'])
  })

  it('orders by target.order, then registration order; factories are returned as is', () => {
    const factory = () => ({ name: 'factory' })
    const registry = new KeelRegistry()
      .registerController({ order: 10 }, { name: 'late' })
      .registerController({ name: 'first' })
      .registerController({ order: -1 }, factory)
      .registerController({}, { name: 'second' })
    expect(ids(registry, view())).toEqual(['factory', 'first', 'second', 'late'])
    expect(registry.controllersFor(view())[0]).toBe(factory)
  })

  it('matchesTarget: an unknown entity or another kind never matches', () => {
    expect(matchesTarget({ entity: 'Nope' }, view())).toBe(false)
    expect(matchesTarget({ view: 'any' }, view())).toBe(true)
    expect(matchesTarget({ viewId: 'Inventory.Product.Quick.DetailView' }, view())).toBe(false)
  })
})

describe('lifecycle', () => {
  it('activates in order, cleans up in reverse order and clears every state on deactivate', () => {
    const log: string[] = []
    const make = (name: string): ViewController => ({
      name,
      activated: (ctx) => {
        log.push(`+${name}`)
        ctx.setMemberState('Price', { readOnly: true })
        ctx.setActionState('X', { disabled: true, reason: name })
        ctx.addAction({ id: name, caption: name, run: () => {} })
        return () => log.push(`-${name}`)
      },
    })
    const runtime = runtimeWith([make('a'), make('b')])
    expect(log).toEqual(['+a', '+b'])
    expect(runtime.getSnapshot().members.Price).toEqual({ readOnly: true })
    expect(runtime.getSnapshot().actions.X).toEqual({ disabled: true, reason: 'a' })
    expect(runtime.getSnapshot().clientActions.map((a) => a.id)).toEqual(['a', 'b'])
    runtime.deactivate()
    expect(log).toEqual(['+a', '+b', '-b', '-a'])
    expect(runtime.getSnapshot()).toMatchObject({ members: {}, actions: {}, clientActions: [] })
  })

  it('StrictMode / strategy switches: activate → deactivate → activate leaves exactly one activation; factories give fresh state', () => {
    let instances = 0
    let active = 0
    const factory = () => {
      const id = ++instances
      return {
        name: `f${id}`,
        activated: (ctx: ControllerContext) => {
          active++
          ctx.setMemberState('Name', { caption: `#${id}` })
          return () => void active--
        },
      }
    }
    const runtime = new ControllerRuntime()
    runtime.activate(view(), [factory]) // StrictMode: mount
    runtime.deactivate() // simulated unmount
    runtime.activate(view(), [factory]) // remount
    runtime.activate(view({ mode: 'create' }), [factory]) // identity change re-activates (deactivates first)
    expect(active).toBe(1)
    expect(instances).toBe(3)
    expect(runtime.getSnapshot().members.Name?.caption).toBe('#3')
  })

  it('a deactivated controller cannot change state any more; failing hooks do not break the others', () => {
    let saved: ControllerContext | null = null
    const error = vi.spyOn(console, 'error').mockImplementation(() => {})
    const runtime = runtimeWith([
      { name: 'bad', activated: () => { throw new Error('boom') } },
      { name: 'good', activated: (ctx) => void (saved = ctx) },
    ])
    expect(saved).not.toBeNull()
    runtime.deactivate()
    const ctx = saved as unknown as ControllerContext
    ctx.setMemberState('Price', { hidden: true })
    expect(runtime.getSnapshot().members).toEqual({})
    expect(error).toHaveBeenCalled()
    error.mockRestore()
  })

  it('publishes a new snapshot only when something changed', () => {
    let ctx: ControllerContext | null = null
    const runtime = runtimeWith([{ activated: (c) => void (ctx = c) }])
    const listener = vi.fn()
    runtime.subscribe(listener)
    const c = ctx as unknown as ControllerContext
    c.setMemberState('Price', { required: true })
    const first = runtime.getSnapshot()
    c.setMemberState('Price', { required: true })
    expect(listener).toHaveBeenCalledTimes(1)
    expect(runtime.getSnapshot()).toBe(first)
  })
})

describe('objectChanged', () => {
  const form = () =>
    createFormControl<Record<string, unknown>>({ defaultValues: { Name: 'Widget', Price: 10, Stock: 5 } })

  it('fires for user edits and ctx.setValue, never for loads, resets or programmatic setValue', () => {
    const f = form()
    const changes: string[] = []
    let ctx: ControllerContext | null = null
    const runtime = new ControllerRuntime()
    runtime.setHost({ ...detailHost(f as never, { Id: '1', Name: 'Widget' }, () => {}, () => {}), api: {} as KeelClient, notify: () => {} })
    runtime.activate(view(), [
      {
        activated: (c) => void (ctx = c),
        objectChanged: (c, e) => {
          changes.push(`${e.member}:${String(e.previous)}→${String(e.value)}`)
          if (e.member === 'Price') c.setValue('Stock', Number(e.value) * 2) // cascades once
        },
      },
    ])
    const unsubscribe = watchObjectChanges(f, runtime)
    f.reset({ Name: 'Loaded', Price: 1, Stock: 1 }) // load
    f.setValue('Name', 'Programmatic') // e.g. a dependent lookup clearing a value
    expect(changes).toEqual([])
    // A user edit: what an editor's field.onChange does.
    void f.register('Price').onChange({ target: { name: 'Price', value: 7 }, type: 'change' })
    expect(changes).toEqual(['Price:1→7', 'Stock:1→14'])
    expect(f.getValues('Stock')).toBe(14)
    expect(f.getFieldState('Stock').isDirty).toBe(true)
    ;(ctx as unknown as ControllerContext).setValue('Name', 'Via ctx')
    expect(changes.at(-1)).toBe('Name:Programmatic→Via ctx')
    ;(ctx as unknown as ControllerContext).setValue('Name', 'Via ctx') // unchanged: no event
    expect(changes).toHaveLength(3)
    expect((ctx as unknown as ControllerContext).object).toMatchObject({ Id: '1', Name: 'Via ctx', Price: 7 })
    unsubscribe()
  })

  it('stops runaway cascades', () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})
    let value = 0
    const runtime = runtimeWith(
      [{ objectChanged: (c) => c.setValue('Price', value + 1) }],
      host({ getValue: () => value, setValue: (_, v) => void (value = Number(v)) }),
    )
    runtime.objectChanged({ member: 'Price', value: 0, previous: -1 })
    expect(value).toBe(16)
    expect(warn).toHaveBeenCalled()
    warn.mockRestore()
  })
})

describe('restrict-only merging', () => {
  it('controllers combine with OR and never lift a restriction', () => {
    expect(mergeMemberStates([{ hidden: true }, { hidden: false, readOnly: true }])).toEqual({ hidden: true, readOnly: true })
    expect(mergeMemberStates([{ caption: 'A' }, { caption: 'B' }])).toEqual({ caption: 'B' })
    expect(mergeMemberStates([{ hidden: false, readOnly: false, required: false }])).toBeUndefined()
    expect(mergeActionStates([{ disabled: false, reason: 'x' }, { disabled: true, reason: 'second' }, { disabled: true, reason: 'third' }])).toEqual({
      disabled: true,
      reason: 'second',
    })
    expect(mergeActionStates([{ hidden: false }])).toBeUndefined()
  })

  it('appearance and server permissions win over a controller', () => {
    // Appearance hides / disables: a controller cannot show or enable.
    expect(restrictEffect({ visible: false }, { hidden: false })).toEqual({ visible: false })
    expect(restrictEffect({ enabled: false }, { readOnly: false })).toEqual({ enabled: false })
    expect(restrictEffect({ backColor: 'red' }, { hidden: true, readOnly: true })).toEqual({ backColor: 'red', visible: false, enabled: false })
    // Server read-only (not editable) stays read-only; a controller can make an editable member read-only and required.
    expect(effectiveField({ editable: false, required: false }, {}, { readOnly: false })).toEqual({ visible: true, readOnly: true, required: false })
    expect(effectiveField({ editable: true, required: false }, {}, { readOnly: true, required: true })).toEqual({ visible: true, readOnly: true, required: true })
    expect(effectiveField({ editable: true, required: true }, {}, { required: false })).toMatchObject({ required: true })
  })

  it('setMemberState merges per controller; null clears only that controller', () => {
    let a: ControllerContext | null = null
    let b: ControllerContext | null = null
    const runtime = runtimeWith([{ activated: (c) => void (a = c) }, { activated: (c) => void (b = c) }])
    const ca = a as unknown as ControllerContext
    const cb = b as unknown as ControllerContext
    ca.setMemberState('Price', { required: true })
    ca.setMemberState('Price', { hidden: true })
    cb.setMemberState('Price', { readOnly: true })
    expect(runtime.getSnapshot().members.Price).toEqual({ required: true, hidden: true, readOnly: true })
    ca.setMemberState('Price', null)
    expect(runtime.getSnapshot().members.Price).toEqual({ readOnly: true })
  })

  it('required members: the resolver adds errors for empty visible members only', async () => {
    let ctx: ControllerContext | null = null
    const runtime = runtimeWith([{ activated: (c) => void (ctx = c) }])
    const c = ctx as unknown as ControllerContext
    c.setMemberState('Name', { required: true })
    c.setMemberState('Code', { required: true, hidden: true })
    const base = async (values: Record<string, unknown>) => ({ values, errors: {} })
    const resolver = withControllerRequired(base as never, runtime)
    const empty = await resolver({ Name: ' ', Code: '' }, undefined, {} as never)
    expect(Object.keys(empty.errors)).toEqual(['Name'])
    const filled = await resolver({ Name: 'x', Code: '' }, undefined, {} as never)
    expect(filled.errors).toEqual({})
  })

  it('list columns: hidden members hide columns without persisting into the user visibility', () => {
    const columns = listColumns(product, product.listView)
    const forced = controllerHiddenColumns(columns, { Price: { hidden: true }, Name: { readOnly: true } })
    expect(Object.values(forced)).toEqual([false])
    const id = Object.keys(forced)[0]!
    expect(withoutForced({ [id]: true }, { [id]: false, Other: false }, forced)).toEqual({ [id]: true, Other: false })
    expect(withoutForced({}, { [id]: false }, forced)).toEqual({})
  })
})

describe('cancelable events and actions', () => {
  const rows: Row[] = [{ Id: '1', Status: 'Open' }, { Id: '2', Status: 'Closed' }]

  it('saving: async controllers run in order; the first cancel stops the rest with its message', async () => {
    const order: string[] = []
    const runtime = runtimeWith([
      { saving: async () => void order.push('a') },
      { saving: (_, e) => { order.push('b'); e.cancel('Too expensive') } },
      { saving: () => void order.push('c') },
    ])
    expect(await runtime.saving('edit', { Price: 1 })).toEqual({ ok: false, message: 'Too expensive' })
    expect(order).toEqual(['a', 'b'])
  })

  it('saving: a throwing controller cancels with the error message; confirm resolves false on deactivate', async () => {
    const error = vi.spyOn(console, 'error').mockImplementation(() => {})
    const failing = runtimeWith([{ saving: () => { throw new Error('nope') } }])
    expect(await failing.saving('create', {})).toEqual({ ok: false, message: 'nope' })
    error.mockRestore()
    let ctx: ControllerContext | null = null
    const runtime = runtimeWith([{ activated: (c) => void (ctx = c) }])
    const answer = (ctx as unknown as ControllerContext).confirm('Sure?')
    expect(runtime.getSnapshot().confirm?.message).toBe('Sure?')
    runtime.deactivate()
    expect(await answer).toBe(false)
  })

  it('actionExecuting can cancel a server action; restrictions disable it with a reason', async () => {
    const executed = vi.fn()
    const runtime = runtimeWith(
      [
        {
          selectionChanged: (ctx, selection) =>
            ctx.setActionState('Demo.Ticket.Close', new Set(selection.map((r) => r.Status)).size > 1 ? { disabled: true, reason: 'Mixed' } : null),
          actionExecuting: (_, e) => {
            if (e.targets.length > 1) e.cancel('One at a time')
          },
          actionExecuted: executed,
        },
      ],
      host({ getSelection: () => rows }),
      view({ kind: 'list', id: product.listView.id, mode: undefined }),
    )
    runtime.selectionChanged(rows)
    expect(runtime.getSnapshot().actions['Demo.Ticket.Close']).toEqual({ disabled: true, reason: 'Mixed' })
    runtime.selectionChanged(rows.slice(0, 1))
    expect(runtime.getSnapshot().actions['Demo.Ticket.Close']).toBeUndefined()
    const info = { id: 'Demo.Ticket.Close', caption: 'Close', source: 'server' as const }
    expect(await runtime.actionExecuting(info, rows)).toEqual({ ok: false, message: 'One at a time' })
    expect(await runtime.actionExecuting(info, rows.slice(0, 1))).toEqual({ ok: true })
    runtime.actionExecuted({ action: info, targets: rows.slice(0, 1) })
    expect(executed).toHaveBeenCalledTimes(1)
  })

  it('client actions: selection rules, controller state, executing hooks and removal', async () => {
    const run = vi.fn()
    let remove: (() => void) | null = null
    const runtime = runtimeWith([
      {
        activated: (ctx) => {
          remove = ctx.addAction({ id: 'copy', caption: 'Copy', selection: 'single', run })
        },
      },
      { actionExecuting: (_, e) => { if (e.action.source === 'client' && e.targets.length === 0) e.cancel() } },
    ])
    const action = runtime.getSnapshot().clientActions[0]!
    expect(clientActionReason(action, [], undefined)).toBeDefined()
    expect(clientActionReason(action, rows.slice(0, 1), undefined)).toBeUndefined()
    expect(clientActionReason(action, rows.slice(0, 1), { disabled: true, reason: 'No' })).toBe('No')
    expect(await runtime.runClientAction('copy', [])).toEqual({ ok: false, message: undefined })
    expect(run).not.toHaveBeenCalled()
    expect(await runtime.runClientAction('copy', rows.slice(0, 1))).toEqual({ ok: true })
    expect(run).toHaveBeenCalledWith(expect.anything(), rows.slice(0, 1))
    ;(remove as unknown as () => void)()
    expect(runtime.getSnapshot().clientActions).toEqual([])
  })
})
