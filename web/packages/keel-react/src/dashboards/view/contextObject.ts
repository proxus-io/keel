// The object of a context dashboard (doc.context: "a dashboard of one machine"): `?this={id}` in the URL, else the first object of the
// entity the viewer can read. Every query binds it to the variable `this`; the server checks that the viewer may read it.

import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { useMeta } from '../../api/hooks'
import { useKeel } from '../../context'
import { findEntity } from '../../model'
import type { DashboardDoc } from '../model/doc'

const ID = /^[0-9A-Za-z_-]{1,64}$/

/** The `this` URL parameter (untrusted: bounded characters). */
export const contextIdFromSearch = (search: string): string | null => {
  const id = new URLSearchParams(search).get('this')
  return id && ID.test(id) ? id : null
}

/** Writes `this` into the current URL (no navigation; other parameters are kept). */
const writeContextId = (id: string | null): void => {
  if (typeof window === 'undefined') return
  const params = new URLSearchParams(window.location.search)
  if (id) params.set('this', id)
  else params.delete('this')
  const search = params.toString()
  window.history.replaceState(window.history.state, '', `${window.location.pathname}${search ? `?${search}` : ''}${window.location.hash}`)
}

export interface ContextObject {
  /** The context entity (null: not a context dashboard). */
  entity: string | null
  /** The chosen object (null while the first object is loading, or when the viewer can read none). */
  id: string | null
  /** True once the id is known or known to be missing. */
  settled: boolean
  choose: (id: string | null) => void
}

export function useContextObject(doc: DashboardDoc): ContextObject {
  const { client } = useKeel()
  const meta = useMeta().data
  const entity = doc.context?.entity ?? null
  const [chosen, setChosen] = useState<string | null>(() => (typeof window === 'undefined' ? null : contextIdFromSearch(window.location.search)))
  const entityMeta = entity ? findEntity(meta, entity) : undefined
  const first = useQuery({
    queryKey: ['keel', 'runtime-dashboards', 'first-object', entity],
    queryFn: ({ signal }) => client.lookup(entity as string, null, 1, signal),
    enabled: !!entity && !chosen && !!entityMeta,
    staleTime: 60_000,
  })
  const row = first.data?.items[0]
  const key = entityMeta?.key ?? 'id'
  const fallback = row && row[key] !== undefined && row[key] !== null ? String(row[key]) : null
  const id = chosen ?? fallback
  return {
    entity,
    id,
    settled: !entity || !!id || first.isError || first.isSuccess || (!!meta && !entityMeta),
    choose: (next) => {
      setChosen(next)
      writeContextId(next)
    },
  }
}
