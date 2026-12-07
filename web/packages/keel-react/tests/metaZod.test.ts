import { describe, expect, it } from 'vitest'
import type { EntityMeta, MemberMeta } from '../src/api/types'
import { detailMembers, isEditable } from '../src/model'
import { createBody, fromFormValue, patchBody, toFormValues } from '../src/schema/formValues'
import { decimalPlaces, entityFormSchema, memberSchema } from '../src/schema/metaZod'
import { product } from './fixtures'

const member = (name: string, entity: EntityMeta = product): MemberMeta => entity.members.find((m) => m.name === name)!
const ok = (m: MemberMeta, v: unknown) => memberSchema(m).safeParse(v).success
const message = (m: MemberMeta, v: unknown) => {
  const r = memberSchema(m).safeParse(v)
  return r.success ? null : r.error.issues[0]?.message
}

/** Sales-like trimming: Cost unreadable but creatable, OwnerId writable, no Delete. */
const salesProduct: EntityMeta = {
  ...product,
  operations: { ...product.operations, delete: false },
  members: product.members.map((m) => (m.name === 'Cost' ? { ...m, canRead: false, canWrite: false, canCreate: true } : m)),
}

describe('meta → zod: member rules', () => {
  it('required strings reject blank and whitespace; maxLength is enforced', () => {
    const name = member('Name') // required, maxLength 200
    expect(message(name, '')).toBe('Required')
    expect(message(name, '   ')).toBe('Required')
    expect(ok(name, 'Widget')).toBe(true)
    expect(message(name, 'x'.repeat(201))).toBe('At most 200 characters')
    expect(ok(name, 'x'.repeat(200))).toBe(true)
  })

  it('optional nullable strings accept empty', () => {
    const code: MemberMeta = { ...member('Name'), required: false, nullable: true, maxLength: 20 }
    expect(ok(code, '')).toBe(true)
  })

  it('decimal: range, scale and precision', () => {
    const price = member('Price') // 0..1_000_000, (18,4)
    expect(ok(price, 0)).toBe(true)
    expect(message(price, -0.01)).toBe('Must be at least 0')
    expect(message(price, 1_000_000.01)).toBe('Must be at most 1,000,000')
    expect(ok(price, 12.3456)).toBe(true)
    expect(message(price, 12.34567)).toBe('At most 4 decimal places')
    expect(message(price, null)).toBe('Required') // non-nullable
    const cost = member('Cost')
    expect(message(cost, 1e15)).toBe('At most 14 digits before the decimal point')
    expect(decimalPlaces(1e-7)).toBe(7)
    expect(decimalPlaces(0.1 + 0.2)).toBeGreaterThan(4) // float noise is not silently accepted
  })

  it('int32: whole numbers in range', () => {
    const stock = member('Stock')
    expect(ok(stock, 5)).toBe(true)
    expect(message(stock, 1.5)).toBe('Must be a whole number')
    expect(ok(stock, 2147483648)).toBe(false)
  })

  it('enum: only declared values', () => {
    const status = member('Status')
    expect(ok(status, 2)).toBe(true)
    expect(message(status, 3)).toBe('Choose one of the listed values')
  })

  it('guid / reference: format, nullability', () => {
    const owner = member('OwnerId') // non-nullable
    expect(ok(owner, 'a0000000-0000-4000-8000-000000000002')).toBe(true)
    expect(message(owner, 'nope')).toBe('Must be a valid identifier')
    expect(message(owner, null)).toBe('Required')
    const category = member('CategoryId') // nullable reference
    expect(ok(category, null)).toBe(true)
    expect(ok(category, '')).toBe(true)
  })

  it('date and json', () => {
    const released = member('ReleasedOn')
    expect(ok(released, '2025-02-28')).toBe(true)
    expect(message(released, '28.02.2025')).toBe('Must be a valid date')
    expect(ok(released, null)).toBe(true)
    const attributes = member('Attributes')
    expect(ok(attributes, '{"color":"red"}')).toBe(true)
    expect(ok(attributes, '')).toBe(true) // nullable
    expect(message(attributes, '{color:red}')).toBe('Must be valid JSON')
  })
})

describe('meta → zod: form schema per mode and permissions', () => {
  it('validates only members the caller may change; read-only values pass through', () => {
    const values = toFormValues(detailMembers(product), {
      Name: 'Widget', Sku: 'SKU-1', Price: 1, Cost: 0.5, Stock: 1, Status: 0, OwnerId: 'a0000000-0000-4000-8000-000000000001',
      UpdatedAt: 'not validated (read-only)',
    })
    expect(entityFormSchema(product, 'edit', detailMembers(product)).safeParse(values).success).toBe(true)
    expect(isEditable(product, member('UpdatedAt'), 'edit')).toBe(false)
  })

  it('create mode requires creatable members such as OwnerId', () => {
    const values = toFormValues(detailMembers(product), { Name: 'Widget', Sku: 'SKU-1' })
    const result = entityFormSchema(product, 'create', detailMembers(product)).safeParse(values)
    expect(result.success).toBe(false)
    expect(result.error?.issues.map((i) => i.path.join('.'))).toEqual(['OwnerId'])
  })

  it('a member the caller cannot read is not on the form (hidden), and not validated in edit mode', () => {
    expect(detailMembers(salesProduct).some((m) => m.name === 'Cost')).toBe(false)
    expect(Object.keys(entityFormSchema(salesProduct, 'edit', detailMembers(salesProduct)).shape)).not.toContain('Cost')
  })

  it('an entity without write permission yields an empty schema in edit mode', () => {
    const viewer: EntityMeta = { ...product, operations: { ...product.operations, write: false, create: false, delete: false } }
    expect(Object.keys(entityFormSchema(viewer, 'edit').shape)).toEqual([])
  })
})

describe('form values ↔ wire values', () => {
  it('round-trips and maps empty values to null', () => {
    const members = detailMembers(product)
    const values = toFormValues(members, { Name: 'A', Attributes: { a: 1 }, CategoryId: null, ReleasedOn: null })
    expect(values.Attributes).toBe('{\n  "a": 1\n}')
    expect(values.CategoryId).toBeNull()
    expect(values.Price).toBe(0)
    expect(fromFormValue(member('Attributes'), values.Attributes!)).toEqual({ a: 1 })
    expect(fromFormValue(member('Attributes'), '')).toBeNull()
    expect(fromFormValue(member('CategoryId'), '')).toBeNull()
  })

  it('PATCH sends only dirty editable members', () => {
    const members = detailMembers(product)
    const values = toFormValues(members, { Name: 'B', Price: 2, UpdatedAt: '2026-01-01T00:00:00Z' })
    expect(patchBody(product, members, values, { Name: true, UpdatedAt: true })).toEqual({ Name: 'B' })
    expect(patchBody(product, members, values, {})).toEqual({})
  })

  it('POST sends set values plus defaults for creatable members the form does not show', () => {
    const members = detailMembers(salesProduct)
    const values = toFormValues(members, { Name: 'New', Sku: 'SKU-9', CategoryId: null })
    const body = createBody(salesProduct, members, values, { OwnerId: 'a0000000-0000-4000-8000-000000000002', Bogus: 1 })
    expect(body).toMatchObject({ OwnerId: 'a0000000-0000-4000-8000-000000000002', Name: 'New', Sku: 'SKU-9' })
    expect(body).not.toHaveProperty('Bogus')
    expect(body).not.toHaveProperty('CategoryId') // empty optional → server default
    expect(body).not.toHaveProperty('UpdatedAt') // read-only
  })
})
