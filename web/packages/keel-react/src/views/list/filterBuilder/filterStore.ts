import type { MemberMeta } from '../../../api/types'
import {
  emptyGroup,
  newSet,
  MAX_CONDITIONS,
  MAX_DEPTH,
  MAX_RELATION_DEPTH,
  nodeId,
  operatorsFor,
  relationTarget,
  type FilterCondition,
  type FilterGroup,
  type FilterNode,
  type FilterRelation,
  type FilterScope,
  type FilterValue,
} from './filterTree'

// ------------------------------------------------------------------ editing (immutable updates by node id)

/**
 * Replaces the node `id` (anywhere in the tree, also inside related conditions) with `update(node)`; null removes it. A related
 * condition's nested group is replaced by an empty group when removed.
 */
export const updateNode = (root: FilterGroup, id: string, update: (node: FilterNode) => FilterNode | null): FilterGroup => {
  const relation = (r: FilterRelation): FilterRelation => {
    if (r.where.id !== id) return { ...r, where: walk(r.where) }
    const next = update(r.where)
    return { ...r, where: next && next.kind === 'group' ? next : emptyGroup(r.where.op) }
  }
  const walk = (group: FilterGroup): FilterGroup => ({
    ...group,
    children: group.children.flatMap((child) => {
      if (child.id === id) {
        const next = update(child)
        return next ? [next] : []
      }
      return child.kind === 'group' ? [walk(child)] : child.kind === 'relation' ? [relation(child)] : [child]
    }),
  })
  return root.id === id ? (update(root) as FilterGroup | null) ?? emptyGroup(root.op) : walk(root)
}

/** Appends `node` to the group `groupId`. */
export const addChild = (root: FilterGroup, groupId: string, node: FilterNode): FilterGroup =>
  updateNode(root, groupId, (g) => (g.kind === 'group' ? { ...g, children: [...g.children, node] } : g))

// ------------------------------------------------------------------ persistence (saved variants)

/**
 * Stored form of the advanced filter in a variant state (`advancedFilter`): a flat node list with parent indexes, so the JSON depth
 * stays constant whatever the nesting (the server keeps it as an opaque, depth-limited UI model; the compiled criteria is the
 * variant's validated `filter`). A related condition is `{parent, relation, rop, depth?}` followed by its nested group (whose parent
 * is the related condition).
 */
export interface StoredFilter {
  v: 1
  nodes: StoredNode[]
}

export type StoredNode =
  | { parent: number; group: 'and' | 'or'; not?: boolean }
  | { parent: number; field: string; op: string; value?: FilterValue; valueTo?: FilterValue; values?: number[]; display?: string; days?: number }
  | { parent: number; relation: string; rop: 'any' | 'none'; depth?: 2 }
  | { parent: number; set: string; display?: string }

export const storeFilter = (root: FilterGroup): StoredFilter => {
  const nodes: StoredNode[] = []
  const walk = (node: FilterNode, parent: number) => {
    if (node.kind === 'group') {
      const index = nodes.length
      nodes.push({ parent, group: node.op, ...(node.not ? { not: true } : {}) })
      node.children.forEach((c) => walk(c, index))
      return
    }
    if (node.kind === 'relation') {
      const index = nodes.length
      nodes.push({ parent, relation: node.relation, rop: node.op, ...(node.depth === 2 ? { depth: 2 as const } : {}) })
      walk(node.where, index)
      return
    }
    if (node.kind === 'set') {
      nodes.push({ parent, set: node.set, ...(node.display ? { display: node.display } : {}) })
      return
    }
    const { field, op, value, valueTo, values, display, days } = node
    nodes.push({
      parent,
      field,
      op,
      ...(value !== undefined ? { value } : {}),
      ...(valueTo !== undefined ? { valueTo } : {}),
      ...(values ? { values } : {}),
      ...(display ? { display } : {}),
      ...(days !== undefined ? { days } : {}),
    })
  }
  walk(root, -1)
  return { v: 1, nodes }
}

const isValue = (v: unknown): v is FilterValue => v === null || ['string', 'number', 'boolean'].includes(typeof v)

/** One restored node with what its children are about (fields and scope of the entity its conditions filter). */
interface Slot {
  group: FilterGroup | null
  relation: FilterRelation | null
  level: number
  relationLevel: number
  fields: readonly MemberMeta[]
  scope: FilterScope | undefined
}

/**
 * Restores a stored filter for the current fields: conditions on fields or operators no longer offered (view or permission changes)
 * are dropped, as are related conditions over relation ends no longer offered (or without `scope`), malformed nodes and anything
 * beyond the limits. Returns null when nothing usable remains.
 */
export const restoreFilter = (stored: unknown, fields: readonly MemberMeta[], scope?: FilterScope): FilterGroup | null => {
  if (typeof stored !== 'object' || stored === null) return null
  const nodes = (stored as { nodes?: unknown }).nodes
  if (!Array.isArray(nodes) || nodes.length === 0) return null
  const slots: Array<Slot | null> = []
  let root: FilterGroup | null = null
  const withWhere = new Set<FilterRelation>()
  let conditions = 0
  nodes.forEach((raw: unknown, index) => {
    slots.push(null)
    if (typeof raw !== 'object' || raw === null) return
    const n = raw as Record<string, unknown>
    const parentIndex = typeof n.parent === 'number' ? n.parent : -2
    const parent = parentIndex >= 0 && parentIndex < index ? slots[parentIndex] : null
    if (index === 0 ? parentIndex !== -1 : !parent) return
    if (n.group === 'and' || n.group === 'or') {
      const level = parent ? parent.level + 1 : 1
      if (level > MAX_DEPTH) return
      // A related condition has exactly one nested group.
      if (parent?.relation && withWhere.has(parent.relation)) return
      if (parent && !parent.group && !parent.relation) return
      const group: FilterGroup = { kind: 'group', id: nodeId(), op: n.group, ...(n.not === true ? { not: true } : {}), children: [] }
      const base = parent ?? { relationLevel: 0, fields, scope }
      slots[index] = { group, relation: null, level, relationLevel: base.relationLevel, fields: base.fields, scope: base.scope }
      if (parent?.relation) {
        parent.relation.where = group
        withWhere.add(parent.relation)
      }
      else if (parent?.group) parent.group.children.push(group)
      else root = group
      return
    }
    if (!parent?.group || conditions >= MAX_CONDITIONS) return
    if (typeof n.relation === 'string') {
      if (n.rop !== 'any' && n.rop !== 'none') return
      const target = relationTarget(parent.scope, n.relation)
      if (!target || parent.relationLevel >= MAX_RELATION_DEPTH || parent.level >= MAX_DEPTH) return
      if (n.depth !== undefined && (n.depth !== 2 || !target.end.transitive)) return
      const relation: FilterRelation = {
        kind: 'relation',
        id: nodeId(),
        relation: target.end.name,
        op: n.rop,
        ...(n.depth === 2 ? { depth: 2 as const } : {}),
        where: emptyGroup('and'),
      }
      slots[index] = {
        group: null,
        relation,
        level: parent.level,
        relationLevel: parent.relationLevel + 1,
        fields: target.fields,
        scope: target.scope,
      }
      parent.group.children.push(relation)
      conditions++
      return
    }
    if (typeof n.set === 'string') {
      // Object sets only outside related conditions; whether the caller may use the set is the server's call (unknown = 400).
      if (parent.relationLevel > 0 || n.set.length === 0 || n.set.length > 80) return
      parent.group.children.push(newSet(n.set, typeof n.display === 'string' ? n.display.slice(0, 200) : undefined))
      conditions++
      return
    }
    if (typeof n.field !== 'string' || typeof n.op !== 'string') return
    const member = parent.fields.find((m) => m.name === n.field)
    if (!member || !operatorsFor(member).includes(n.op as FilterCondition['op'])) return
    const condition: FilterCondition = { kind: 'condition', id: nodeId(), field: member.name, op: n.op as FilterCondition['op'] }
    if (isValue(n.value)) condition.value = n.value
    if (isValue(n.valueTo)) condition.valueTo = n.valueTo
    if (Array.isArray(n.values)) condition.values = n.values.filter((v): v is number => typeof v === 'number').slice(0, 200)
    if (typeof n.display === 'string') condition.display = n.display.slice(0, 200)
    if (typeof n.days === 'number' && Number.isInteger(n.days)) condition.days = n.days
    parent.group.children.push(condition)
    conditions++
  })
  const result = root as FilterGroup | null
  return result && result.children.length > 0 ? result : null
}
