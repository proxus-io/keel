import type { EntityMeta } from '../../api/types'
import type { GraphEdge, GraphNode, GraphResult, GraphTruncation, RelationMeta } from '../../api/graphTypes'

/** The related objects of one object along one relation end (the Relations panel). */
export interface RelationGroup {
  end: RelationMeta
  nodes: GraphNode[]
  /** Readable neighbors left out by the fan-out limit. */
  omitted: number
}

/**
 * Groups a neighbors result by the relation ends of `entity` (meta order). An edge whose source is the object is its forward (`out`)
 * end, one whose target is the object its inverse (`in`) end; a self loop counts as forward. Ends with no neighbor are left out.
 */
export const relationGroups = (entity: EntityMeta, id: string, result: GraphResult): RelationGroup[] => {
  const nodes = new Map(result.nodes.map((n) => [n.id, n]))
  const groups = new Map<string, RelationGroup>()
  for (const end of entity.relations ?? []) groups.set(`${end.relation}|${end.direction}`, { end, nodes: [], omitted: 0 })
  for (const edge of result.edges) {
    const out = edge.from === id
    if (!out && edge.to !== id) continue
    const group = groups.get(`${edge.relation}|${out ? 'out' : 'in'}`)
    const neighbor = nodes.get(out ? edge.to : edge.from)
    if (group && neighbor && !group.nodes.some((n) => n.id === neighbor.id)) group.nodes.push(neighbor)
  }
  for (const cut of result.truncated) {
    if (cut.id !== id) continue
    for (const group of groups.values()) if (group.end.name === cut.relation) group.omitted += cut.omitted
  }
  return [...groups.values()].filter((g) => g.nodes.length > 0 || g.omitted > 0)
}

/** The explorer's accumulated graph: nodes and edges of every expansion, truncation per node and relation end. */
export interface GraphState {
  nodes: Map<string, GraphNode>
  edges: Map<string, GraphEdge>
  truncated: Map<string, GraphTruncation>
  /** Nodes whose neighbors were loaded. */
  expanded: Set<string>
  limitReached: boolean
}

export const emptyGraph = (): GraphState => ({ nodes: new Map(), edges: new Map(), truncated: new Map(), expanded: new Set(), limitReached: false })

export const edgeKey = (e: GraphEdge) => `${e.relation}|${e.from}|${e.to}`

/** Merges a result (an expansion of `expandedFrom`, when given) into a new state; a node keeps its smallest depth. */
export const mergeGraph = (state: GraphState, result: GraphResult, expandedFrom?: string): GraphState => {
  const nodes = new Map(state.nodes)
  const base = expandedFrom ? (nodes.get(expandedFrom)?.depth ?? 0) : 0
  for (const n of result.nodes) {
    const depth = expandedFrom ? base + n.depth : n.depth
    const known = nodes.get(n.id)
    if (!known || known.depth > depth) nodes.set(n.id, { ...n, depth })
  }
  const edges = new Map(state.edges)
  for (const e of result.edges) edges.set(edgeKey(e), e)
  const truncated = new Map(state.truncated)
  for (const t of result.truncated) truncated.set(`${t.id}|${t.relation}`, t)
  const expanded = new Set(state.expanded)
  if (expandedFrom) expanded.add(expandedFrom)
  return { nodes, edges, truncated, expanded, limitReached: state.limitReached || result.limitReached }
}

export interface Positioned {
  node: GraphNode
  x: number
  y: number
}

export const COLUMN_WIDTH = 260
export const ROW_HEIGHT = 84

/**
 * Layered layout: columns by depth (breadth-first distance from the seed over both edge directions; unreachable nodes after the last
 * column), rows within a column by entity then label, each column centered on the seed's row. Deterministic for the same graph.
 */
export const layoutGraph = (state: GraphState, seed: string): Positioned[] => {
  const adjacent = new Map<string, string[]>()
  const link = (a: string, b: string) => adjacent.set(a, [...(adjacent.get(a) ?? []), b])
  for (const e of state.edges.values()) {
    link(e.from, e.to)
    link(e.to, e.from)
  }
  const level = new Map<string, number>([[seed, 0]])
  const queue = [seed]
  while (queue.length > 0) {
    const current = queue.shift()!
    for (const next of adjacent.get(current) ?? []) {
      if (level.has(next) || !state.nodes.has(next)) continue
      level.set(next, level.get(current)! + 1)
      queue.push(next)
    }
  }
  const last = Math.max(0, ...level.values())
  const columns = new Map<number, GraphNode[]>()
  for (const node of state.nodes.values()) {
    const column = level.get(node.id) ?? last + 1
    columns.set(column, [...(columns.get(column) ?? []), node])
  }
  const positioned: Positioned[] = []
  for (const [column, members] of columns) {
    members.sort((a, b) => a.entity.localeCompare(b.entity) || (a.label ?? '').localeCompare(b.label ?? '') || a.id.localeCompare(b.id))
    const top = -((members.length - 1) * ROW_HEIGHT) / 2
    members.forEach((node, i) => positioned.push({ node, x: column * COLUMN_WIDTH, y: top + i * ROW_HEIGHT }))
  }
  return positioned
}

/** Legend colors (Mantine palette names), assigned by entity in first-seen order. */
export const PALETTE = ['blue', 'teal', 'grape', 'orange', 'cyan', 'pink', 'lime', 'indigo', 'red', 'yellow'] as const

export const entityColors = (state: GraphState): Map<string, (typeof PALETTE)[number]> => {
  const colors = new Map<string, (typeof PALETTE)[number]>()
  for (const node of state.nodes.values()) if (!colors.has(node.entity)) colors.set(node.entity, PALETTE[colors.size % PALETTE.length] ?? 'blue')
  return colors
}

/** Relation end names offered by the explorer's filter: every end of the entities in the graph (and the seed entity). */
export const relationNames = (entities: readonly (EntityMeta | undefined)[]): string[] =>
  [...new Set(entities.flatMap((e) => (e?.relations ?? []).map((r) => r.name)))].sort((a, b) => a.localeCompare(b))
