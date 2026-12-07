import { useQueries, useQueryClient } from '@tanstack/react-query'
import { useMemo } from 'react'
import { fetchRows, keelKeys, useMeta } from '../../api/hooks'
import type { CollectionMeta, CollectionSource, EntityMeta, MemberMeta, QueryRequest, Row, RowsPage } from '../../api/types'
import { useKeel } from '../../context'
import { entityCollections, lineMembers, linesBody, toLineValues, type LinesBody } from '../../schema/collections'

/** Lines loaded per aggregated collection (the inline grid is not paged). */
export const LINES_REQUEST: QueryRequest = { take: 1000 }

export interface AggregatedPart {
  collection: CollectionMeta
  element: EntityMeta
  /** Grid columns: element members without the key and the inverse reference. */
  members: MemberMeta[]
}

/** Form values with the aggregated lines under each collection's name. */
export type DetailFormValues = Record<string, unknown>

/**
 * Aggregated collections of an entity (edited inline in its detail form) and, in edit mode, their current lines
 * (POST .../collections/{name}/query, take ≤ 1000).
 */
export function useAggregated(entity: EntityMeta, id: string | undefined) {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  const meta = useMeta()
  const parts = useMemo<AggregatedPart[]>(
    () =>
      entityCollections(entity, meta.data)
        .filter(({ collection }) => collection.kind === 'aggregated')
        .map(({ collection, element }) => ({ collection, element, members: lineMembers(element, collection) })),
    [entity, meta.data],
  )
  const sourceOf = (part: AggregatedPart): CollectionSource => ({ entityId: entity.id, id: id ?? '', collection: part.collection.name })
  const keyOf = (part: AggregatedPart) => keelKeys.collectionRows(part.element.id, sourceOf(part), LINES_REQUEST)

  const queries = useQueries({
    queries: parts.map((part) => ({
      queryKey: keyOf(part),
      queryFn: ({ signal }: { signal: AbortSignal }) => fetchRows(client, part.element, LINES_REQUEST, sourceOf(part), signal),
      enabled: !!id,
    })),
  })

  const rows: Record<string, Row[]> = {}
  parts.forEach((part, i) => {
    rows[part.collection.name] = queries[i]?.data?.rows ?? []
  })

  /** Latest cached lines (e.g. right after a save refetched them, before this component re-rendered). */
  const latestRows = (): Record<string, Row[]> => {
    const result: Record<string, Row[]> = {}
    for (const part of parts) result[part.collection.name] = queryClient.getQueryData<RowsPage>(keyOf(part))?.rows ?? []
    return result
  }

  /** The form's line values for the given rows (empty in create mode). */
  const lineValues = (source: Record<string, Row[]>): Record<string, unknown> => {
    const values: Record<string, unknown> = {}
    for (const part of parts) {
      values[part.collection.name] = (source[part.collection.name] ?? []).map((row) => toLineValues(part.element, part.members, row))
    }
    return values
  }

  /** Bodies of every aggregated collection for a save; collections without changes are left out. */
  const bodies = (values: DetailFormValues, originals: Record<string, Row[]>): Record<string, LinesBody> => {
    const result: Record<string, LinesBody> = {}
    for (const part of parts) {
      const lines = (values[part.collection.name] ?? []) as Parameters<typeof linesBody>[3]
      const body = linesBody(part.element, part.collection, part.members, lines, originals[part.collection.name] ?? [])
      if (body.items.length > 0) result[part.collection.name] = body
    }
    return result
  }

  const refetch = async (): Promise<Record<string, Row[]>> => {
    await Promise.all(queries.map((q) => q.refetch()))
    return latestRows()
  }

  return {
    parts,
    rows,
    isLoading: !!id && queries.some((q) => q.isLoading),
    error: queries.find((q) => q.error)?.error ?? null,
    latestRows,
    lineValues,
    bodies,
    refetch,
  }
}
