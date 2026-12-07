import { describe, expect, it } from 'vitest'
import { canDeleteObject, canWriteObject, CAN_DELETE, CAN_WRITE, isEditable } from '../src/model'
import { patchBody, toFormValues } from '../src/schema/formValues'
import { product } from './fixtures'

const name = product.members.find((m) => m.name === 'Name')!

describe('per-object capabilities ($canWrite / $canDelete of GET by id)', () => {
  it('render an object outside the caller\'s write scope read-only (instead of failing on Save)', () => {
    const foreign = { Id: 'x', Name: 'Drill', [CAN_WRITE]: false, [CAN_DELETE]: false }
    expect(canWriteObject(product, foreign)).toBe(false)
    expect(canDeleteObject(product, foreign)).toBe(false)
    expect(isEditable(product, name, 'edit', foreign)).toBe(false)
    const own = { ...foreign, [CAN_WRITE]: true }
    expect(isEditable(product, name, 'edit', own)).toBe(true)
    expect(canDeleteObject(product, own)).toBe(false)
  })

  it('fall back to the type-level operations when the object has no capability columns', () => {
    const saved = { Id: 'x', Name: 'Drill' } // e.g. a PATCH response
    expect(canWriteObject(product, saved)).toBe(product.operations.write)
    expect(isEditable(product, name, 'edit', saved)).toBe(isEditable(product, name, 'edit'))
    expect(canWriteObject({ ...product, operations: { ...product.operations, write: false } }, { [CAN_WRITE]: true })).toBe(false)
    // Creation is not scoped by an object.
    expect(isEditable(product, name, 'create', { [CAN_WRITE]: false })).toBe(isEditable(product, name, 'create'))
  })

  it('never put capability columns into form values or PATCH bodies', () => {
    const values = toFormValues(product.members, { Name: 'Drill', [CAN_WRITE]: true, [CAN_DELETE]: true })
    expect(Object.keys(values).some((k) => k.startsWith('$'))).toBe(false)
    expect(Object.keys(patchBody(product, product.members, values, { Name: true, [CAN_WRITE]: true }))).toEqual(['Name'])
  })
})

describe('telemetry time range refresh', () => {
  it('re-anchors a relative preset to now, so Refresh shows new readings', async () => {
    const { presetRange, refreshedRange } = await import('../src/views/telemetry/timeRange')
    const mounted = Date.UTC(2026, 11, 4, 10, 0, 10) // ranges end at the next full minute (10:01)
    const value = { preset: '1h', range: presetRange('1h', mounted) }
    expect(refreshedRange(value, mounted + 30_000)).toBeNull() // same minute: refetch the current query
    expect(refreshedRange(value, mounted + 5 * 60_000)).toEqual({ from: '2026-12-04T09:06:00.000Z', to: '2026-12-04T10:06:00.000Z' })
    expect(refreshedRange({ preset: null, range: value.range }, mounted + 5 * 60_000)).toBeNull() // custom ranges stay
  })
})
