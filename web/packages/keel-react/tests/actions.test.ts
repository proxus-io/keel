import { describe, expect, it } from 'vitest'
import {
  ACTIONS,
  actionEnabled,
  actionErrorMessage,
  actionIds,
  groupActions,
  parameterDefaults,
  parametersBody,
  parametersEntity,
  pruneSelection,
  serverActions,
  splitErrors,
  toggleAll,
  toggleSelection,
} from '../src/actions/actions'
import { KeelApiError } from '../src/api/client'
import type { ActionMeta, EntityMeta, ParameterMemberMeta } from '../src/api/types'
import { entityFormSchema } from '../src/schema/metaZod'
import { product } from './fixtures'

const percent: ParameterMemberMeta = {
  id: 'Inventory.PriceAdjustment.Percent', name: 'Percent', dataType: 'decimal', caption: 'Change (%)', order: 0, required: false,
  nullable: false, isKey: false, readOnly: false, hidden: false, rangeMin: -90, rangeMax: 500, filterable: true, sortable: true,
  groupable: true, canRead: true, canWrite: true, canCreate: true, default: 10,
} as ParameterMemberMeta
const reason: ParameterMemberMeta = { ...percent, id: 'Inventory.PriceAdjustment.Reason', name: 'Reason', dataType: 'string', caption: 'Reason', nullable: true, maxLength: 200, rangeMin: undefined, rangeMax: undefined, default: null }

const action = (a: Partial<ActionMeta> & Pick<ActionMeta, 'name'>): ActionMeta => ({
  id: `Inventory.Product.${a.name}`, caption: a.name, selection: 'multiple', kind: 'simple', requiredOperation: 'write', order: 0, ...a,
})
const activate = action({ name: 'Activate', order: 1 })
const discontinue = action({ name: 'Discontinue', order: 2, selection: 'single', confirmation: 'Sure?' })
const adjust = action({
  name: 'AdjustPrice', order: 3, kind: 'popup', category: 'Pricing',
  parameters: { id: 'Inventory.PriceAdjustment', caption: 'Adjust price', members: [percent, reason] },
})
const setStatus = action({ name: 'SetStatus', order: 4, kind: 'singleChoice', category: 'Pricing', choices: [{ value: 'Active', caption: 'Active' }] })
const report = action({ name: 'Report', order: 0, selection: 'none', requiredOperation: 'read' })
const entity: EntityMeta = { ...product, actions: [setStatus, adjust, discontinue, activate, report] }

describe('server actions', () => {
  it('are listed in declaration order and grouped by category (single-choice menus stay buttons)', () => {
    expect(serverActions(entity).map((a) => a.name)).toEqual(['Report', 'Activate', 'Discontinue', 'AdjustPrice', 'SetStatus'])
    const { buttons, menus } = groupActions(serverActions(entity))
    expect(buttons.map((a) => a.name)).toEqual(['Report', 'Activate', 'Discontinue', 'SetStatus'])
    expect(menus).toEqual([['Pricing', [adjust]]])
    expect(serverActions(product)).toEqual([])
  })

  it('are enabled by the selection count and, on loaded objects, by $actions', () => {
    const a = { Id: 'a' }
    const b = { Id: 'b' }
    expect(actionEnabled(activate, [])).toBe(false)
    expect(actionEnabled(activate, [a, b])).toBe(true)
    expect(actionEnabled(discontinue, [a, b])).toBe(false)
    expect(actionEnabled(discontinue, [a])).toBe(true)
    expect(actionEnabled(report, [])).toBe(true)
    // A loaded object lists the actions its permissions and TargetCriteria allow.
    expect(actionEnabled(activate, [{ ...a, [ACTIONS]: ['Inventory.Product.Discontinue'] }])).toBe(false)
    expect(actionEnabled(discontinue, [{ ...a, [ACTIONS]: ['Inventory.Product.Discontinue'] }])).toBe(true)
  })

  it('send the target keys (none for selection "none")', () => {
    expect(actionIds(entity, activate, [{ Id: 'a' }, { Id: 'b' }])).toEqual(['a', 'b'])
    expect(actionIds(entity, report, [{ Id: 'a' }])).toEqual([])
  })

  it('build a popup form from the parameters object with its initializer defaults', () => {
    const pseudo = parametersEntity(adjust)!
    expect(pseudo.caption).toBe('Adjust price')
    expect(pseudo.members.every((m) => m.canCreate && !m.readOnly)).toBe(true)
    const values = parameterDefaults(adjust)
    expect(values).toEqual({ Percent: 10, Reason: '' })
    expect(parametersBody(pseudo.members, values)).toEqual({ Percent: 10, Reason: null })
    const schema = entityFormSchema(pseudo, 'create')
    expect(schema.safeParse({ Percent: 900, Reason: '' }).success).toBe(false)
    expect(schema.safeParse({ Percent: -5, Reason: 'x' }).success).toBe(true)
    expect(parametersEntity(activate)).toBeNull()
  })

  it('map 400 errors to fields (case-insensitive) and object-level messages', () => {
    const error = new KeelApiError(400, { status: 400, detail: 'One or more validation errors occurred.', errors: { percent: ['Too high'], '': ['Product: below cost'], Other: ['x'] } }, '')
    expect(splitErrors(error, [percent, reason])).toEqual({ fields: { Percent: 'Too high' }, general: ['Product: below cost', 'x'] })
    expect(splitErrors(new KeelApiError(403, { detail: 'no' }, ''), [percent])).toEqual({ fields: {}, general: [] })
    expect(splitErrors(new Error('boom'), [percent])).toEqual({ fields: {}, general: [] })
  })

  it('explain failures, including targets that fail the action criteria', () => {
    const invalid = new KeelApiError(400, { detail: 'The action does not apply to some objects.', invalidIds: ['a', 'b'] }, '')
    expect(actionErrorMessage(invalid)).toBe('The action does not apply to some objects. (2 selected objects not applicable)')
    expect(actionErrorMessage(new KeelApiError(400, { detail: 'x', errors: { '': ['Vetoed.'] } }, ''))).toBe('Vetoed.')
    expect(actionErrorMessage(new KeelApiError(403, { detail: 'Not allowed.' }, ''))).toBe('Not allowed.')
  })
})

describe('grid selection', () => {
  const order = ['a', 'b', 'c', 'd', 'e']

  it('toggles single rows and remembers the anchor', () => {
    let s = toggleSelection(new Set(), order, 'b', null, false)
    expect([...s.selected]).toEqual(['b'])
    expect(s.anchor).toBe('b')
    s = toggleSelection(s.selected, order, 'b', s.anchor, false)
    expect(s.selected.size).toBe(0)
  })

  it('selects ranges with Shift+click in both directions, keeping the anchor', () => {
    const first = toggleSelection(new Set(), order, 'b', null, false)
    const range = toggleSelection(first.selected, order, 'd', first.anchor, true)
    expect([...range.selected].sort()).toEqual(['b', 'c', 'd'])
    expect(range.anchor).toBe('b')
    const back = toggleSelection(new Set(['e']), order, 'a', 'c', true)
    expect([...back.selected].sort()).toEqual(['a', 'b', 'c', 'e'])
    // Without an anchor (or for an unloaded anchor) Shift+click is a plain toggle.
    expect([...toggleSelection(new Set(), order, 'c', 'zz', true).selected]).toEqual(['c'])
  })

  it('selects all loaded rows, clears when all are selected, and prunes unloaded keys', () => {
    expect([...toggleAll(new Set(['a']), order)]).toEqual(order)
    expect(toggleAll(new Set(order), order).size).toBe(0)
    expect(toggleAll(new Set(), []).size).toBe(0)
    expect([...pruneSelection(new Set(['a', 'x']), order)]).toEqual(['a'])
  })
})
