import { memberSchema, type DataType, type MemberMeta } from '@keel/react'
import { describe, expect, it } from 'vitest'
import type { z } from 'zod'
import * as generated from '../../src/generated/keel.g'
import model from '../../src/generated/keel.model.g.json'
import { createAppRegistry } from '../../src/registry'

interface ModelMember {
  id: string
  name: string
  dataType: DataType
  caption: string
  order: number
  isRequired?: boolean
  isNullable?: boolean
  isKey?: boolean
  readOnly?: boolean
  maxLength?: number
  precision?: number
  scale?: number
  rangeMin?: number
  rangeMax?: number
  enumValues?: { name: string; value: number; caption: string }[]
  reference?: string
  editorAlias?: string
}

/** A model member (keel.model.g.json) as /api/meta would serve it to a caller with full access. */
const asMeta = (m: ModelMember): MemberMeta => ({
  ...m,
  required: !!m.isRequired,
  nullable: !!m.isNullable,
  filterable: true,
  sortable: true,
  groupable: true,
  canRead: true,
  canWrite: true,
  canCreate: true,
})

/** Probe values per data type in the representation the generated (wire) and meta-built (form) schemas share. */
const probes = (m: ModelMember): unknown[] => {
  switch (m.dataType) {
    case 'string':
      return ['abc', ' ', 'x'.repeat(m.maxLength ?? 300), 'x'.repeat((m.maxLength ?? 300) + 1)]
    case 'int32':
      return [0, -5, 7, 1.5, 2147483647, 2147483648, ...(m.rangeMax !== undefined ? [m.rangeMax, m.rangeMax + 1] : [])]
    case 'decimal':
    case 'double':
      return [0, -0.01, 12.5, ...(m.rangeMin !== undefined ? [m.rangeMin - 1] : []), ...(m.rangeMax !== undefined ? [m.rangeMax, m.rangeMax + 0.5] : [])]
    case 'enum':
      return [...(m.enumValues ?? []).map((e) => e.value), 99]
    case 'guid':
      return ['a0000000-0000-4000-8000-000000000002', 'not-a-guid']
    case 'date':
      return ['2025-02-28', '28.02.2025']
    default:
      return []
  }
}

describe('generated zod (keel emit ts) vs meta-built zod', () => {
  const schemas = generated as unknown as Record<string, z.ZodObject | undefined>
  for (const entity of model.entities.filter((e) => e.kind === 'entity')) {
    it(`${entity.id}: create schemas accept and reject the same member values`, () => {
      const create = schemas[`${entity.name}CreateSchema`]
      expect(create, `${entity.name}CreateSchema is generated`).toBeDefined()
      let compared = 0
      for (const m of entity.members as ModelMember[]) {
        if (m.isKey || m.readOnly) continue
        const wire = create!.shape[m.name] as z.ZodType
        const form = memberSchema(asMeta(m))
        for (const value of probes(m)) {
          // Scale/precision checks exist only on the meta-built side (the generated schema types decimals as number).
          if (m.dataType === 'decimal' && typeof value === 'number' && !Number.isInteger(value * 10_000)) continue
          expect(form.safeParse(value).success, `${m.name} = ${JSON.stringify(value)}`).toBe(wire.safeParse(value).success)
          compared++
        }
      }
      expect(compared).toBeGreaterThan(0)
    })
  }
})

describe('sample registry', () => {
  it('registers the Product.DetailView override from overrides/ and the sku editor alias', () => {
    const registry = createAppRegistry()
    expect(registry.viewIds).toEqual(['Product.DetailView'])
    const sku = asMeta((model.entities.find((e) => e.name === 'Product')!.members as ModelMember[]).find((m) => m.name === 'Sku')!)
    expect(sku.editorAlias).toBe('sku')
    expect(registry.editorFor(sku)?.name).toBe('SkuEditor')
  })
})
