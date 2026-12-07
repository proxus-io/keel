import { ifMatch, type KeelClient } from './client'
import type {
  Me,
  TenantItem,
  TenantPatch,
  TenantsPage,
  UserDetail,
  UserHistoryPage,
  UserLookupPage,
  UsersPage,
  UsersQuery,
} from './usersTypes'

const seg = (value: string) => encodeURIComponent(value)

/** Maximum ids per `GET /api/users/lookup?ids=` request. */
export const MAX_LOOKUP_IDS = 100

/** The query string of `GET /api/users` (empty values omitted). */
export const usersQueryString = (query: UsersQuery): string => {
  const params = new URLSearchParams()
  const search = query.search?.trim()
  if (search) params.set('search', search)
  if (query.status && query.status !== 'active') params.set('status', query.status)
  if (query.skip) params.set('skip', String(query.skip))
  if (query.take) params.set('take', String(query.take))
  return params.size ? `?${params}` : ''
}

/** A JSON body carrying the audit reason, or none when the reason is empty (the server needs no body then). */
export const withReason = <T extends object>(body: T | undefined, reason?: string | null): (T & { reason?: string }) | undefined => {
  const text = reason?.trim()
  if (!text) return body
  return { ...(body ?? ({} as T)), reason: text }
}

/**
 * User directory, role assignment and operator requests of a {@link KeelClient}. Writes take the user's `version` (If-Match) and an
 * optional audit reason (sent in the JSON body: headers cannot carry non-Latin-1 text).
 */
export const usersApi = (client: KeelClient) => ({
  me: async (signal?: AbortSignal): Promise<Me> => (await client.send('GET', '/me', undefined, signal)).json() as Promise<Me>,
  list: async (query: UsersQuery, signal?: AbortSignal): Promise<UsersPage> =>
    (await client.send('GET', `/users${usersQueryString(query)}`, undefined, signal)).json() as Promise<UsersPage>,
  get: async (id: string, signal?: AbortSignal): Promise<UserDetail> =>
    (await client.send('GET', `/users/${seg(id)}`, undefined, signal)).json() as Promise<UserDetail>,
  history: async (id: string, signal?: AbortSignal): Promise<UserHistoryPage> =>
    (await client.send('GET', `/users/${seg(id)}/history`, undefined, signal)).json() as Promise<UserHistoryPage>,
  setRoles: async (id: string, roles: readonly string[], version: number, reason?: string | null): Promise<UserDetail> =>
    (await client.send('PUT', `/users/${seg(id)}/roles`, withReason({ roles: [...roles] }, reason), undefined, ifMatch(String(version)))).json() as Promise<UserDetail>,
  setActive: async (id: string, active: boolean, version: number, reason?: string | null): Promise<UserDetail> =>
    (await client.send('POST', `/users/${seg(id)}/${active ? 'activate' : 'deactivate'}`, withReason(undefined, reason), undefined, ifMatch(String(version)))).json() as Promise<UserDetail>,
  /** Users by name (`search`: active users only) or by id (`ids`: any, at most {@link MAX_LOOKUP_IDS}). */
  lookup: async (query: { search?: string; ids?: readonly string[]; take?: number }, signal?: AbortSignal): Promise<UserLookupPage> => {
    const params = new URLSearchParams()
    if (query.search) params.set('search', query.search)
    if (query.ids?.length) params.set('ids', query.ids.slice(0, MAX_LOOKUP_IDS).join(','))
    if (query.take) params.set('take', String(query.take))
    return (await client.send('GET', `/users/lookup${params.size ? `?${params}` : ''}`, undefined, signal)).json() as Promise<UserLookupPage>
  },
  tenants: async (signal?: AbortSignal): Promise<TenantsPage> =>
    (await client.send('GET', '/tenants', undefined, signal)).json() as Promise<TenantsPage>,
  patchTenant: async (id: string, patch: TenantPatch, reason?: string | null): Promise<TenantItem> =>
    (await client.send('PATCH', `/tenants/${seg(id)}`, withReason(patch, reason))).json() as Promise<TenantItem>,
})

export type UsersApi = ReturnType<typeof usersApi>
