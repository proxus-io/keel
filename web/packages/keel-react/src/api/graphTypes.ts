import type { KeelClient } from './client'

/** One relation end of an entity (`relations` in /api/meta): only ends the caller may traverse are listed. */
export interface RelationMeta {
  /** End name on this entity (unique per entity), e.g. `partOf` or `hasPart`. */
  name: string
  caption: string
  /** Relation id `{SourceEntityId}.{Name}` (edges carry it). */
  relation: string
  /** `out`: this entity is the relation's source; `in`: the inverse end. */
  direction: 'out' | 'in'
  /** The entity at the other end. */
  entityId: string
  /** False for a reference followed forward (at most one neighbor). */
  many: boolean
  transitive?: boolean
  containment?: boolean
}

export type GraphDirection = 'both' | 'out' | 'in'

/** Body of `POST /api/graph/neighbors|expand|path`. */
export interface GraphRequest {
  entity: string
  id: string
  relations?: string[]
  direction?: GraphDirection
  depth?: number
  limit?: number
  maxNodes?: number
  toEntity?: string
  toId?: string
  maxLength?: number
}

export interface GraphNode {
  entity: string
  id: string
  /** Null when the caller cannot read the display member. */
  label: string | null
  depth: number
}

/** An edge in the relation's forward direction: `from` is the source object, `to` the target. */
export interface GraphEdge {
  relation: string
  from: string
  to: string
}

/** `omitted` readable neighbors of `id` along end `relation` were not returned (fan-out or limits). */
export interface GraphTruncation {
  entity: string
  id: string
  relation: string
  omitted: number
}

export interface GraphResult {
  nodes: GraphNode[]
  edges: GraphEdge[]
  truncated: GraphTruncation[]
  limitReached: boolean
  /** Path requests only. */
  found?: boolean
}

export type GraphOperation = 'neighbors' | 'expand' | 'path'

/** Runs a graph operation (per-hop security on the server: objects the caller cannot read are absent and never traversed). */
export const fetchGraph = async (client: KeelClient, operation: GraphOperation, request: GraphRequest, signal?: AbortSignal): Promise<GraphResult> => {
  const response = await client.send('POST', `/graph/${operation}`, request, signal)
  return (await response.json()) as GraphResult
}
