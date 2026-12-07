// The first readable object of each object variable whose default is "first" (the builder preview's variable values).

import { useQueries } from '@tanstack/react-query'
import { useKeel } from '../../context'
import { useMeta } from '../../api/hooks'
import { findEntity } from '../../model'
import type { DashboardDoc, ObjectVariable } from '../model/doc'

export function useFirstObjects(doc: DashboardDoc): Record<string, string> {
  const { client } = useKeel()
  const meta = useMeta().data
  const wanted = (doc.variables ?? []).filter(
    (v): v is ObjectVariable => v.kind === 'object' && !!v.entity && (v.default === undefined || v.default === 'first'),
  )
  const results = useQueries({
    queries: wanted.map((v) => ({
      queryKey: ['keel', 'runtime-dashboards', 'first-object', v.entity],
      queryFn: ({ signal }: { signal: AbortSignal }) => client.lookup(v.entity, null, 1, signal),
      staleTime: 60_000,
      enabled: !!findEntity(meta, v.entity),
    })),
  })
  const ids: Record<string, string> = {}
  wanted.forEach((v, i) => {
    const entity = findEntity(meta, v.entity)
    const row = results[i]?.data?.items[0]
    const key = entity?.key ?? 'id'
    if (row && row[key] !== undefined && row[key] !== null) ids[v.name] = String(row[key])
  })
  return ids
}
