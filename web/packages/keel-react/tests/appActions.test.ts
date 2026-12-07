import { describe, expect, it } from 'vitest'
import type { ActionMeta, MetaDocument } from '../src/api/types'
import { appActionCommands, appActionsOf, requestAppAction, subscribeAppActionRequests, type AppActionRequest } from '../src/shell/appActions/appActionCommands'
import { appCommands, registerPaletteCommands } from '../src/shell/palette/paletteCommands'

const action = (over: Partial<ActionMeta>): ActionMeta => ({
  id: 'Demo.App.X',
  name: 'X',
  caption: 'X',
  selection: 'none',
  kind: 'simple',
  requiredOperation: 'write',
  order: 0,
  ...over,
})

const recalc = action({ id: 'Demo.App.Recalculate', name: 'Recalculate', caption: 'Recalculate KPIs', kind: 'popup', order: 1 })
const ping = action({ id: 'Demo.App.Ping', name: 'Ping', caption: 'Ping', order: 0 })
const mode = action({
  id: 'Demo.App.Mode',
  name: 'Mode',
  caption: 'Mode',
  kind: 'singleChoice',
  order: 2,
  choices: [
    { value: 'Fast', caption: 'Fast' },
    { value: 'Safe', caption: 'Safe' },
  ],
})

const meta = (appActions?: ActionMeta[]): MetaDocument => ({ roles: ['Manager'], administrative: false, navigation: [], entities: [], appActions })

describe('app actions in the palette and the header menu', () => {
  it('lists only the app actions of the trimmed meta, ordered', () => {
    expect(appActionsOf(undefined)).toEqual([])
    expect(appActionsOf(meta())).toEqual([])
    expect(appActionsOf(meta([recalc, mode, ping])).map((a) => a.id)).toEqual(['Demo.App.Ping', 'Demo.App.Recalculate', 'Demo.App.Mode'])
  })

  it('offers one palette entry per action (per choice for single-choice actions) that starts it', () => {
    const started: AppActionRequest[] = []
    const commands = appActionCommands(meta([recalc, mode, ping]), (r) => started.push(r))
    expect(commands.map((c) => c.id)).toEqual(['app:Demo.App.Ping', 'app:Demo.App.Recalculate', 'app:Demo.App.Mode:Fast', 'app:Demo.App.Mode:Safe'])
    expect(commands.map((c) => c.label)).toEqual(['Ping', 'Recalculate KPIs…', 'Mode: Fast', 'Mode: Safe'])
    expect(new Set(commands.map((c) => c.group))).toEqual(new Set(['Actions']))
    for (const c of commands) c.run()
    expect(started.map((r) => [r.action.id, r.value])).toEqual([
      ['Demo.App.Ping', undefined],
      ['Demo.App.Recalculate', undefined],
      ['Demo.App.Mode', 'Fast'],
      ['Demo.App.Mode', 'Safe'],
    ])
  })

  it('a caller without app actions (deny by default) gets no entry', () => {
    expect(appActionCommands(meta(), () => {})).toEqual([])
  })

  it('palette requests reach the subscribed host until it unsubscribes', () => {
    const seen: string[] = []
    const off = subscribeAppActionRequests((r) => seen.push(r.action.id))
    const unregister = registerPaletteCommands(({ meta: m }) => appActionCommands(m, requestAppAction))
    const entry = appCommands({ meta: meta([ping]), navigate: () => {} }).find((c) => c.id === 'app:Demo.App.Ping')
    entry?.run()
    off()
    requestAppAction({ action: ping })
    unregister()
    expect(seen).toEqual(['Demo.App.Ping'])
    expect(appCommands({ meta: meta([ping]), navigate: () => {} }).some((c) => c.id.startsWith('app:'))).toBe(false)
  })
})
