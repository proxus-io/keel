// Read-only REST helpers of the viewer (the builder owns the CRUD hooks): the dashboard record and the batched query endpoint.

import { useQuery } from '@tanstack/react-query'
import type { KeelClient } from '../../api/client'
import { useKeel } from '../../context'
import type { DashboardQueryRequest, DashboardQueryResponse, DashboardRecord } from '../model/wire'
import { createQueryBatcher, type QueryBatcher } from './batcher'

const seg = (value: string) => encodeURIComponent(value)

export const dashboardViewKeys = {
  record: (id: string) => ['keel', 'dashboards', 'record', id] as const,
}

/** GET /api/dashboards/{id}: the document, the viewer's rights and the widgets the viewer cannot read. */
export const fetchDashboardRecord = async (client: KeelClient, id: string, signal?: AbortSignal): Promise<DashboardRecord> =>
  (await client.send('GET', `/dashboards/${seg(id)}`, undefined, signal)).json() as Promise<DashboardRecord>

/** POST /api/dashboards/query (executed as the viewer; per-query status). */
export const postDashboardQuery = async (client: KeelClient, request: DashboardQueryRequest, signal?: AbortSignal): Promise<DashboardQueryResponse> =>
  (await client.send('POST', '/dashboards/query', request, signal)).json() as Promise<DashboardQueryResponse>

const batchers = new WeakMap<KeelClient, QueryBatcher>()

/** The query batcher of a client (one per client: every dashboard on the page shares it). */
export const batcherOf = (client: KeelClient): QueryBatcher => {
  let b = batchers.get(client)
  if (!b) {
    b = createQueryBatcher((request, signal) => postDashboardQuery(client, request, signal))
    batchers.set(client, b)
  }
  return b
}

/** The dashboard record (no retry on 403/404: the page shows the problem). */
export const useDashboardRecord = (id: string) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: dashboardViewKeys.record(id),
    queryFn: ({ signal }) => fetchDashboardRecord(client, id, signal),
    retry: (count, error) => count < 2 && !(error && typeof error === 'object' && 'status' in error && [401, 403, 404].includes((error as { status: number }).status)),
  })
}
