// Requests of the runtime dashboard endpoints (contract: ../model/wire.ts). Writes send If-Match with the record version; a 409 means
// someone else saved in between (see isDashboardConflict).

import { ifMatch, KeelApiError, type KeelClient } from '../../api/client'
import type { DashboardDoc } from '../model/doc'
import type { DashboardQueryRequest, DashboardQueryResponse, DashboardRecord, DashboardSharing, DashboardSummary } from '../model/wire'

export interface DashboardList {
  items: DashboardSummary[]
  canCreate: boolean
  canShare: boolean
}

export interface DashboardVersionInfo {
  version: number
  updatedAt: string
  updatedBy?: string | null
  message?: string | null
}

export interface DashboardWrite {
  doc: DashboardDoc
  sharing?: DashboardSharing
  message?: string
}

const seg = (value: string) => encodeURIComponent(value)
const json = async <T>(response: Response): Promise<T> => (await response.json()) as T

/** Runtime dashboard requests of a {@link KeelClient}. */
export const dashboardsApi = (client: KeelClient) => ({
  list: async (signal?: AbortSignal): Promise<DashboardList> => json(await client.send('GET', '/dashboards', undefined, signal)),
  get: async (id: string, signal?: AbortSignal): Promise<DashboardRecord> => json(await client.send('GET', `/dashboards/${seg(id)}`, undefined, signal)),
  create: async (body: { doc: DashboardDoc; sharing?: DashboardSharing }): Promise<DashboardRecord> =>
    json(await client.send('POST', '/dashboards', body)),
  update: async (id: string, version: number, body: DashboardWrite): Promise<DashboardRecord> =>
    json(await client.send('PUT', `/dashboards/${seg(id)}`, body, undefined, ifMatch(String(version)))),
  remove: async (id: string, version: number): Promise<void> => {
    await client.send('DELETE', `/dashboards/${seg(id)}`, undefined, undefined, ifMatch(String(version)))
  },
  versions: async (id: string, signal?: AbortSignal): Promise<{ items: DashboardVersionInfo[] }> =>
    json(await client.send('GET', `/dashboards/${seg(id)}/versions`, undefined, signal)),
  version: async (id: string, version: number, signal?: AbortSignal): Promise<DashboardRecord> =>
    json(await client.send('GET', `/dashboards/${seg(id)}/versions/${version}`, undefined, signal)),
  restore: async (id: string, version: number, current: number): Promise<DashboardRecord> =>
    json(await client.send('POST', `/dashboards/${seg(id)}/restore/${version}`, undefined, undefined, ifMatch(String(current)))),
  duplicate: async (id: string, title?: string): Promise<DashboardRecord> =>
    json(await client.send('POST', `/dashboards/${seg(id)}/duplicate`, title ? { title } : {})),
  fromCode: async (codeId: string): Promise<DashboardRecord> => json(await client.send('POST', `/dashboards/from-code/${seg(codeId)}`)),
  query: async (request: DashboardQueryRequest, signal?: AbortSignal): Promise<DashboardQueryResponse> =>
    json(await client.send('POST', '/dashboards/query', request, signal)),
})

export const dashboardKeys = {
  all: ['keel', 'runtime-dashboards'] as const,
  list: () => ['keel', 'runtime-dashboards', 'list'] as const,
  one: (id: string) => ['keel', 'runtime-dashboards', 'one', id] as const,
  versions: (id: string) => ['keel', 'runtime-dashboards', 'versions', id] as const,
  version: (id: string, version: number) => ['keel', 'runtime-dashboards', 'version', id, version] as const,
  query: (request: DashboardQueryRequest) => ['keel', 'runtime-dashboards', 'query', request] as const,
}

/** 409 / 412 on a dashboard write: the stored version is no longer the one the editor started from. */
export const isDashboardConflict = (error: unknown): boolean =>
  error instanceof KeelApiError && (error.status === 409 || error.status === 412)
