import { useQuery } from '@tanstack/react-query'
import { useKeel } from '../context'
import { keelKeys, useInfiniteRows } from './hooks'
import type { EntityMeta, QueryRequest, Row, SortSpec } from './types'

/** Rows per tree level page (lazy: a level is loaded when its parent is expanded). */
export const TREE_PAGE_SIZE = 200

/** `$hasChildren` of a tree level row: whether the node has children the caller can read. */
export const HAS_CHILDREN = '$hasChildren'

/** The query of one level of the caller's visible tree (`parent: null` = its roots). */
export const treeLevelRequest = (parent: string | null, sort: readonly SortSpec[]): QueryRequest => {
  const request: QueryRequest = { tree: { parent }, take: TREE_PAGE_SIZE }
  if (sort.length > 0) request.sort = sort.map((s) => (s.desc ? { field: s.field, desc: true } : { field: s.field }))
  return request
}

/** One keyset-paged level of a tree entity (cached under the entity's rows, so writes refresh it). */
export const useTreeLevel = (entity: EntityMeta, parent: string | null, sort: readonly SortSpec[], enabled = true) =>
  useInfiniteRows(entity, treeLevelRequest(parent, sort), enabled)

/** The breadcrumb of a tree node as the caller sees the tree: topmost visible ancestor first, the parent last. */
export const useAncestors = (entity: EntityMeta, id: string | undefined) => {
  const { client } = useKeel()
  const node = id ?? ''
  return useQuery<Row[]>({
    queryKey: [...keelKeys.entity(entity.id), 'ancestors', node],
    queryFn: async ({ signal }) => (await client.ancestors(entity.id, node, signal)).items,
    enabled: !!entity.hierarchy && node !== '',
  })
}
