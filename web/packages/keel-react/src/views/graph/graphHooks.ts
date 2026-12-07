import { useQuery } from '@tanstack/react-query'
import { useMeta } from '../../api/hooks'
import { fetchGraph, type GraphRequest } from '../../api/graphTypes'
import type { EntityMeta } from '../../api/types'
import { useKeel } from '../../context'
import { findEntity } from '../../model'

/** Query keys of the graph API (under `['keel','graph']`). */
export const graphKeys = {
  all: ['keel', 'graph'] as const,
  neighbors: (entity: string, id: string) => ['keel', 'graph', 'neighbors', entity, id] as const,
}

/** The readable neighbors of one object along every traversable relation end (the Relations panel). */
export const useNeighbors = (entity: EntityMeta, id: string) => {
  const { client } = useKeel()
  const enabled = (entity.relations?.length ?? 0) > 0
  return useQuery({
    queryKey: graphKeys.neighbors(entity.id, id),
    queryFn: ({ signal }) => fetchGraph(client, 'neighbors', { entity: entity.id, id, limit: 20 } satisfies GraphRequest, signal),
    enabled,
  })
}

/** Entity metadata by id (undefined for entities the caller cannot see). */
export const useEntityLookup = (): ((entityId: string) => EntityMeta | undefined) => {
  const meta = useMeta()
  return (entityId: string) => findEntity(meta.data, entityId)
}
