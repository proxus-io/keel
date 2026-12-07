import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import type { KeelClient } from '../api/client'
import { KeelApiError } from '../api/client'
import { usersApi } from '../api/usersApi'
import type { TenantPatch, UserDetail, UsersQuery } from '../api/usersTypes'
import { useKeel } from '../context'
import { createUserBatcher, isGuid, type UserBatcher } from './users'

/** Query keys of user administration; the identity (signed-in user and view-as session) partitions every cache. */
export const usersKeys = {
  all: ['keel', 'users'] as const,
  me: (identity: string) => ['keel', 'users', identity, 'me'] as const,
  list: (identity: string, query: UsersQuery) => ['keel', 'users', identity, 'list', query] as const,
  detail: (identity: string, id: string) => ['keel', 'users', identity, 'detail', id] as const,
  history: (identity: string, id: string) => ['keel', 'users', identity, 'history', id] as const,
  ref: (identity: string, id: string) => ['keel', 'users', identity, 'ref', id.toLowerCase()] as const,
  search: (identity: string, search: string) => ['keel', 'users', identity, 'search', search] as const,
  tenants: (identity: string) => ['keel', 'users', identity, 'tenants'] as const,
}

/** The cache identity of the current caller (user id, plus the view-as token when one is active). */
export function useUsersIdentity(): string {
  const { user, viewAs } = useKeel()
  return `${user?.id ?? 'anonymous'}|${viewAs?.token ?? ''}`
}

/** `GET /api/me`; a 404 (user directory disabled on the server) leaves `data` undefined without retries. */
export function useMe(enabled = true) {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  return useQuery({
    queryKey: usersKeys.me(identity),
    queryFn: ({ signal }) => usersApi(client).me(signal),
    staleTime: 60_000,
    retry: false,
    enabled,
  })
}

export function useUsers(query: UsersQuery) {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  return useQuery({
    queryKey: usersKeys.list(identity, query),
    queryFn: ({ signal }) => usersApi(client).list(query, signal),
    placeholderData: keepPreviousData,
    retry: false,
  })
}

export function useUser(id: string) {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  return useQuery({ queryKey: usersKeys.detail(identity, id), queryFn: ({ signal }) => usersApi(client).get(id, signal), retry: false })
}

export function useUserHistory(id: string) {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  return useQuery({ queryKey: usersKeys.history(identity, id), queryFn: ({ signal }) => usersApi(client).history(id, signal), retry: false })
}

/** Role and status changes of one user; each result replaces the cached detail and refreshes lists, history and `me`. */
export function useUserMutations(id: string) {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  const queryClient = useQueryClient()
  const done = (detail: UserDetail) => {
    queryClient.setQueryData(usersKeys.detail(identity, id), detail)
    void queryClient.invalidateQueries({ queryKey: usersKeys.all })
  }
  return {
    setRoles: useMutation({
      mutationFn: (v: { roles: readonly string[]; version: number; reason?: string | null }) => usersApi(client).setRoles(id, v.roles, v.version, v.reason),
      onSuccess: done,
    }),
    setActive: useMutation({
      mutationFn: (v: { active: boolean; version: number; reason?: string | null }) => usersApi(client).setActive(id, v.active, v.version, v.reason),
      onSuccess: done,
    }),
  }
}

const batchers = new WeakMap<KeelClient, UserBatcher>()

/** The lookup batcher of a client (one per client: ids of every `UserName` rendered in the same tick share one request). */
export const userBatcher = (client: KeelClient): UserBatcher => {
  let batcher = batchers.get(client)
  if (!batcher) {
    const api = usersApi(client)
    batcher = createUserBatcher(async (ids) => (await api.lookup({ ids })).items)
    batchers.set(client, batcher)
  }
  return batcher
}

/** The user referenced by `id` (name, active), batched and cached per caller; null when unknown or not visible. */
export function useUserRef(id: unknown) {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  const valid = isGuid(id)
  return useQuery({
    queryKey: usersKeys.ref(identity, valid ? id : ''),
    queryFn: () => userBatcher(client).load(id as string),
    enabled: valid,
    staleTime: 5 * 60_000,
    retry: (count, error) => !(error instanceof KeelApiError) && count < 1,
  })
}

/** Active users matching `search` (the user editor's dropdown). */
export function useUserSearch(search: string, enabled: boolean) {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  return useQuery({
    queryKey: usersKeys.search(identity, search),
    queryFn: ({ signal }) => usersApi(client).lookup({ search: search || undefined, take: 20 }, signal),
    enabled,
    staleTime: 30_000,
    placeholderData: keepPreviousData,
    retry: false,
  })
}

/** Operator: every tenant. */
export function useTenants() {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  return useQuery({ queryKey: usersKeys.tenants(identity), queryFn: ({ signal }) => usersApi(client).tenants(signal), retry: false })
}

export function useTenantMutation() {
  const { client } = useKeel()
  const identity = useUsersIdentity()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (v: { id: string; patch: TenantPatch; reason?: string | null }) => usersApi(client).patchTenant(v.id, v.patch, v.reason),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: usersKeys.tenants(identity) }),
  })
}
