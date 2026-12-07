import { describe, expect, it } from 'vitest'
import { crit } from '../src/api/criteria'
import type { RelationMeta } from '../src/api/graphTypes'
import { OBJECT_SET_NAME, type ObjectSetInfo } from '../src/api/objectSetsApi'
import type { Criteria, EntityMeta } from '../src/api/types'
import { en } from '../src/i18n/messages.en'
import { tr } from '../src/i18n/messages.tr'
import {
  captionUpdate,
  describeTraverse,
  editable,
  nameError,
  pageRows,
  setChoices,
  setFromSearch,
  setSearch,
  suggestName,
  withSet,
} from '../src/objectSets/objectSetModel'
import { addChild, restoreFilter, storeFilter } from '../src/views/list/filterBuilder/filterStore'
import { criteriaToFilter } from '../src/views/list/filterBuilder/fromCriteria'
import {
  compileFilter,
  countConditions,
  describeFilter,
  emptyGroup,
  filterFields,
  invalidConditions,
  newRelation,
  newSet,
  relationEnds,
  type FilterGroup,
  type FilterScope,
} from '../src/views/list/filterBuilder/filterTree'
import { product } from './fixtures'

const end: RelationMeta = { name: 'partOf', caption: 'Part of', relation: 'x.partOf', direction: 'out', entityId: 'Test.Line', many: false }
const machine: EntityMeta = { ...product, relations: [end] }
const line: EntityMeta = { ...product, id: 'Test.Line', caption: 'Line', relations: [] }
const scope: FilterScope = { entity: machine, entityOf: (id) => (id === machine.id ? machine : id === line.id ? line : undefined) }
const fields = filterFields(machine)

const info = (name: string, scope: ObjectSetInfo['scope'], extra: Partial<ObjectSetInfo> = {}): ObjectSetInfo => ({
  id: scope === 'code' ? null : `id-${name}-${scope}`,
  name,
  caption: `${name} (${scope})`,
  captions: {},
  defaultCaption: `${name} (${scope})`,
  entity: machine.id,
  targetEntity: machine.id,
  targetCaption: 'Machine',
  scope,
  ownerId: null,
  ownerName: null,
  mine: scope === 'user',
  canEdit: scope !== 'code',
  criteria: null,
  traverse: [],
  sort: [],
  createdAt: null,
  updatedAt: null,
  version: 1,
  ...extra,
})

describe('object sets in the filter builder', () => {
  it('compiles an "In object set" condition to inSet and describes it with its caption', () => {
    const root: FilterGroup = { ...emptyGroup('and'), children: [newSet('Demo.Hot', 'Hot machines')] }
    expect(compileFilter(root, fields, scope)).toEqual({ inSet: 'Demo.Hot' })
    expect(describeFilter(root, fields, false, scope)).toBe('in set "Hot machines"')
    expect(countConditions(root)).toBe(1)
    expect(invalidConditions(root, fields, scope).size).toBe(0)
    expect(crit.inSet('Demo.Hot')).toEqual({ inSet: 'Demo.Hot' })
  })

  it('rejects a set inside a related condition (the server allows inSet only at the top level)', () => {
    const relation = newRelation(relationEnds(scope)[0]!)
    const nested = newSet('Demo.Hot')
    const root: FilterGroup = { ...emptyGroup('and'), children: [{ ...relation, where: { ...emptyGroup('and'), children: [nested] } }] }
    expect(invalidConditions(root, fields, scope).has(nested.id)).toBe(true)
    expect(criteriaToFilter({ relation: 'partOf', op: 'any', where: { inSet: 'Demo.Hot' } }, fields, { scope }).dropped).toBe(1)
  })

  it('round-trips criteria with sets (also negated) through the builder and the variant storage', () => {
    const criteria: Criteria = {
      and: [{ inSet: 'Demo.Hot' }, { field: 'Name', op: 'contains', value: 'W' }, { not: { inSet: 'Mine' } }],
    }
    const decoded = criteriaToFilter(criteria, fields, { scope, setCaption: (n) => (n === 'Demo.Hot' ? 'Hot machines' : undefined) })
    expect(decoded.dropped).toBe(0)
    const group = decoded.group!
    expect(compileFilter(group, fields, scope)).toEqual(criteria)
    const first = group.children[0]
    expect(first?.kind === 'set' ? first.display : null).toBe('Hot machines')
    const restored = restoreFilter(JSON.parse(JSON.stringify(storeFilter(group))), fields, scope)
    expect(compileFilter(restored, fields, scope)).toEqual(criteria)
    expect(describeFilter(restored!, fields, false, scope)).toContain('in set "Hot machines"')
    // Malformed set nodes are dropped.
    expect(criteriaToFilter({ inSet: 'A', field: 'Name' } as unknown as Criteria, fields, { scope }).dropped).toBe(1)
    expect(restoreFilter({ v: 1, nodes: [{ parent: -1, group: 'and' }, { parent: 0, set: '' }] }, fields, scope)).toBeNull()
  })

  it('drops a stored set inside a related condition', () => {
    const relation = newRelation(end)
    const root = addChild({ ...emptyGroup('and'), children: [relation] }, relation.where.id, newSet('Demo.Hot'))
    const restored = restoreFilter(storeFilter(root), fields, scope)
    expect(compileFilter(restored, fields, scope)).toEqual({ relation: 'partOf', op: 'any' })
  })
})

describe('object sets menu', () => {
  it('offers one set per name for the entity: personal over shared over code, by caption', () => {
    const sets = [info('B', 'code'), info('B', 'tenant'), info('A', 'tenant'), info('A', 'user'), info('C', 'code', { targetEntity: 'Other' })]
    expect(setChoices(sets, machine.id)).toEqual([
      { name: 'A', caption: 'A (user)' },
      { name: 'B', caption: 'B (tenant)' },
    ])
    expect(setChoices(undefined, machine.id)).toEqual([])
  })

  it('applies a set as a condition of the advanced filter', () => {
    const choice = { name: 'A', caption: 'Set A' }
    const fresh = withSet(null, choice)
    expect(compileFilter(fresh, fields, scope)).toEqual({ inSet: 'A' })
    const and: FilterGroup = { ...emptyGroup('and'), children: [{ kind: 'condition', id: 'c', field: 'Name', op: 'contains', value: 'x' }] }
    expect(compileFilter(withSet(and, choice), fields, scope)).toEqual({ and: [{ field: 'Name', op: 'contains', value: 'x' }, { inSet: 'A' }] })
    const or: FilterGroup = { ...and, op: 'or' }
    expect(compileFilter(withSet(or, choice), fields, scope)).toEqual({ and: [{ field: 'Name', op: 'contains', value: 'x' }, { inSet: 'A' }] })
    expect(withSet(or, choice).children[0]).toBe(or)
  })

  it('proposes and validates names like the server', () => {
    expect(suggestName('Kritik kaynak makineleri')).toBe('KritikKaynakMakineleri')
    expect(suggestName('  42 hot ones!')).toBe('HotOnes')
    expect(suggestName('!!!')).toBe('')
    expect(nameError('Demo.Critical_Welders-2')).toBeNull()
    expect(nameError('1abc')).toBe('objectSets.nameInvalid')
    expect(nameError('a b')).toBe('objectSets.nameInvalid')
    expect(OBJECT_SET_NAME.test('a'.repeat(81))).toBe(false)
  })
})

describe('object sets page', () => {
  it('sorts by entity and caption, and only stored sets the caller may change are editable', () => {
    const rows = pageRows([info('Z', 'tenant', { targetCaption: 'B' }), info('Y', 'code', { targetCaption: 'A' }), info('X', 'user', { targetCaption: 'B' })])
    expect(rows.map((r) => r.name)).toEqual(['Y', 'X', 'Z'])
    expect(rows.map(editable)).toEqual([false, true, true])
    expect(editable(info('S', 'tenant', { canEdit: false }))).toBe(false)
  })

  it('opens a set in its list through ?set=, ignoring invalid names', () => {
    expect(setFromSearch(setSearch('Demo.Hot'))).toBe('Demo.Hot')
    expect(setFromSearch('?set=%3Cscript%3E')).toBeNull()
    expect(setFromSearch('')).toBeNull()
  })

  it('updates the caption of the current locale, keeping other translations', () => {
    const translated = info('A', 'tenant', { captions: { en: 'Hot', tr: 'Sıcak' }, defaultCaption: 'Hot' })
    expect(captionUpdate(translated, 'tr', 'Çok sıcak')).toEqual({ caption: 'Hot', captions: { en: 'Hot', tr: 'Çok sıcak' } })
    expect(captionUpdate(info('B', 'user'), 'tr', 'Yeni')).toEqual({ caption: 'Yeni', captions: {} })
    expect(describeTraverse([{ relation: 'installedIn' }, { relation: 'documentedBy', direction: 'out' }])).toBe('installedIn → documentedBy')
  })

  it('has every text in English and Turkish', () => {
    const keys = Object.keys(en).filter((k) => k.startsWith('objectSets.') || k.startsWith('filter.set.'))
    expect(keys.length).toBeGreaterThan(30)
    for (const key of keys) expect((tr as Record<string, string>)[key]).toBeTruthy()
  })
})
