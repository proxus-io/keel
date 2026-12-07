import {
  keepPreviousData,
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
  type QueryClient,
} from '@tanstack/react-query'
import { useKeel } from '../context'
import { findEntity } from '../model'
import { requestedLocale } from '../i18n/i18n'
import type { KeelClient } from './client'
import { rememberWeekStart } from './periods'
import {
  VERSION,
  type ActionRequest,
  type CollectionSource,
  type EntityMeta,
  type GroupsPage,
  type MetaDocument,
  type QueryRequest,
  type Row,
  type RowsPage,
  type ViewVariantState,
} from './types'

/** Query keys. Every key starts with 'keel' and the entity id, so one entity's caches can be invalidated together. */
export const keelKeys = {
  /** Per requested UI locale ("" = server-negotiated); invalidate ['keel', 'meta'] to refresh every locale. */
  meta: (locale: string = requestedLocale() ?? '') => ['keel', 'meta', locale] as const,
  entity: (entityId: string) => ['keel', 'entity', entityId] as const,
  rows: (entityId: string, request: QueryRequest) => ['keel', 'entity', entityId, 'rows', request] as const,
  groups: (entityId: string, request: QueryRequest) => ['keel', 'entity', entityId, 'groups', request] as const,
  object: (entityId: string, id: string) => ['keel', 'entity', entityId, 'object', id] as const,
  lookup: (entityId: string, search: string) => ['keel', 'entity', entityId, 'lookup', search] as const,
  newObject: (entityId: string) => ['keel', 'entity', entityId, 'new'] as const,
  /**
   * Element queries of one owner's collection. Kept under the element entity, so invalidating the element entity (e.g. after
   * creating a child) refreshes them; `invalidateOwned` refreshes all collections of one owner object.
   */
  /** Change history of one object (under the entity: refreshed by every write of it). */
  history: (entityId: string, id: string) => ['keel', 'entity', entityId, 'history', id] as const,
  /** Saved variants of one list view (per signed-in user). */
  variants: (viewId: string) => ['keel', 'views', viewId, 'variants'] as const,
  collection: (elementEntityId: string, source: CollectionSource) =>
    ['keel', 'entity', elementEntityId, 'collection', source.entityId, source.id, source.collection] as const,
  collectionRows: (elementEntityId: string, source: CollectionSource, request: QueryRequest) =>
    [...keelKeys.collection(elementEntityId, source), 'rows', request] as const,
  collectionGroups: (elementEntityId: string, source: CollectionSource, request: QueryRequest) =>
    [...keelKeys.collection(elementEntityId, source), 'groups', request] as const,
}

/** Rows of an entity list, or of a collection's elements when `source` is set. */
export const fetchRows = (client: KeelClient, entity: EntityMeta, request: QueryRequest, source?: CollectionSource | null, signal?: AbortSignal) =>
  source
    ? client.collectionQuery<RowsPage>(source.entityId, source.id, source.collection, request, signal)
    : client.rows(entity, request, signal)

/** Groups / totals of an entity list, or of a collection's elements when `source` is set. */
export const fetchGroups = (client: KeelClient, entity: EntityMeta, request: QueryRequest, source?: CollectionSource | null, signal?: AbortSignal) =>
  source
    ? client.collectionQuery<GroupsPage>(source.entityId, source.id, source.collection, request, signal)
    : client.groups(entity, request, signal)

const rowsKey = (entity: EntityMeta, request: QueryRequest, source?: CollectionSource | null) =>
  source ? keelKeys.collectionRows(entity.id, source, request) : keelKeys.rows(entity.id, request)

/** The version of a loaded object ($version), sent back as If-Match. */
export const versionOf = (object: Row | null | undefined): string | null => {
  const v = object?.[VERSION]
  return typeof v === 'string' && v ? v : null
}

/** /api/meta for the signed-in caller (ETag-revalidated by the client). */
export const useMeta = () => {
  const { client } = useKeel()
  return useQuery<MetaDocument>({
    queryKey: keelKeys.meta(),
    queryFn: ({ signal }) => client.meta(signal).then(rememberWeekStart),
    staleTime: 5 * 60_000,
    refetchOnWindowFocus: true,
  })
}

export const useEntityMeta = (entityId: string): { entity: EntityMeta | undefined; isLoading: boolean; error: unknown } => {
  const meta = useMeta()
  return { entity: findEntity(meta.data, entityId), isLoading: meta.isLoading, error: meta.error }
}

/** Keyset-paged rows: each page passes the previous page's `next` cursor. With `source`: the elements of a collection. */
export const useInfiniteRows = (entity: EntityMeta, request: QueryRequest, enabled = true, source?: CollectionSource | null) => {
  const { client } = useKeel()
  return useInfiniteQuery({
    queryKey: rowsKey(entity, request, source),
    queryFn: ({ pageParam, signal }) =>
      fetchRows(client, entity, pageParam ? { ...request, after: pageParam } : request, source, signal),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.next ?? undefined,
    placeholderData: keepPreviousData,
    enabled,
  })
}

/** An object's change history, newest first, one page (`take` entries) at a time. */
export const useHistory = (entityId: string, id: string, take = 50, enabled = true) => {
  const { client } = useKeel()
  return useInfiniteQuery({
    queryKey: keelKeys.history(entityId, id),
    queryFn: ({ pageParam, signal }) => client.history(entityId, id, { take, before: pageParam }, signal),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.next ?? undefined,
    enabled,
  })
}

/** Groups / totals (groupBy and/or aggregates). With `source`: of the elements of a collection. */
export const useGroups = (entity: EntityMeta, request: QueryRequest, enabled = true, source?: CollectionSource | null) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: source ? keelKeys.collectionGroups(entity.id, source, request) : keelKeys.groups(entity.id, request),
    queryFn: ({ signal }) => fetchGroups(client, entity, request, source, signal),
    placeholderData: keepPreviousData,
    enabled,
  })
}

export const useObject = (entityId: string, id: string | undefined) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: keelKeys.object(entityId, id ?? ''),
    queryFn: ({ signal }) => client.get(entityId, id!, signal),
    enabled: !!id,
  })
}

export const useLookup = (entityId: string | undefined, search: string, enabled = true, excludeSubtree: string | null = null) => {
  const { client } = useKeel()
  const target = entityId ?? ''
  return useQuery({
    queryKey: excludeSubtree ? [...keelKeys.lookup(target, search), excludeSubtree] : keelKeys.lookup(target, search),
    queryFn: ({ signal }) => client.lookup(target, search || null, 20, signal, excludeSubtree),
    enabled: enabled && !!entityId,
    placeholderData: keepPreviousData,
    staleTime: 15_000,
  })
}

/** Drops cached rows, groups and lookups of an entity after a mutation; the edited object is refreshed separately. */
export const invalidateEntity = (queryClient: QueryClient, entityId: string) =>
  queryClient.invalidateQueries({
    queryKey: keelKeys.entity(entityId),
    predicate: (q) => q.queryKey[3] !== 'object',
  })

/** Refreshes the collection queries of one owner object (all of its collections when `collection` is omitted). */
export const invalidateOwned = (queryClient: QueryClient, ownerEntityId: string, ownerId: string, collection?: string) =>
  queryClient.invalidateQueries({
    queryKey: ['keel', 'entity'],
    predicate: (q) =>
      q.queryKey[3] === 'collection' &&
      q.queryKey[4] === ownerEntityId &&
      q.queryKey[5] === ownerId &&
      (collection === undefined || q.queryKey[6] === collection),
  })

/**
 * After a write of `entityId`: its lists and lookups, the collections of the written object (aggregated parts are saved with it)
 * and the loaded owner objects whose collections contain this entity (their $counts) are refreshed.
 */
export const invalidateAfterWrite = async (queryClient: QueryClient, entityId: string, id?: string) => {
  const meta = queryClient.getQueryData<MetaDocument>(keelKeys.meta())
  const owners = (meta?.entities ?? []).filter((e) => e.collections?.some((c) => c.entityId === entityId))
  await Promise.all([
    invalidateEntity(queryClient, entityId),
    id ? invalidateOwned(queryClient, entityId, id) : Promise.resolve(),
    ...owners.map((o) => queryClient.invalidateQueries({ queryKey: [...keelKeys.entity(o.id), 'object'] })),
  ])
}

/** Keeps the fields a write response does not carry (e.g. $counts) when the response replaces the cached object. */
const mergeSaved = (saved: Row) => (old: Row | undefined): Row => (old ? { ...old, ...saved } : saved)

export const useCreateObject = (entityId: string) => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (body: Row) => client.create(entityId, body),
    onSuccess: async () => {
      await invalidateAfterWrite(queryClient, entityId)
    },
  })
}

export interface PatchVariables {
  body: Row
  /** The $version the changes were made on: sent as If-Match (409 isConcurrencyConflict when it is stale). */
  version?: string | null
}

export const usePatchObject = (entityId: string, id: string | undefined) => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({ body, version }: PatchVariables) => client.patch(entityId, id!, body, version),
    onSuccess: async (object) => {
      queryClient.setQueryData<Row>(keelKeys.object(entityId, id!), mergeSaved(object))
      await invalidateAfterWrite(queryClient, entityId, id)
    },
  })
}

export interface DeleteVariables {
  id: string
  version?: string | null
}

export const useDeleteObject = (entityId: string) => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (vars: string | DeleteVariables) => {
      const { id, version } = typeof vars === 'string' ? { id: vars, version: null } : vars
      return client.delete(entityId, id, version)
    },
    onSuccess: async (_, vars) => {
      const id = typeof vars === 'string' ? vars : vars.id
      queryClient.removeQueries({ queryKey: keelKeys.object(entityId, id) })
      await invalidateAfterWrite(queryClient, entityId, id)
    },
  })
}

/**
 * Defaults of a new object (GET /api/data/{entity}/new: the class initializers and EntityLogic.OnCreated, e.g. Status = Draft,
 * OwnerId = current user). Never cached: each create form asks again.
 */
export const useNewObject = (entityId: string, enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: keelKeys.newObject(entityId),
    queryFn: ({ signal }) => client.newObject(entityId, signal),
    enabled,
    staleTime: 0,
    gcTime: 0,
  })
}

export interface RunActionVariables {
  actionId: string
  request: ActionRequest
  /** The single target's $version (If-Match; ignored for several targets). */
  version?: string | null
}

/**
 * Runs a server action. On success every cached query of the entity (rows, groups, lookups and loaded objects) is refreshed,
 * since an action may change any of its targets (and, through entity logic, other objects).
 */
export const useRunAction = (entityId: string) => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({ actionId, request, version }: RunActionVariables) => client.runAction(actionId, request, version),
    onSuccess: async (result) => {
      if (result.refresh) await queryClient.invalidateQueries({ queryKey: ['keel', 'entity'] })
      else await queryClient.invalidateQueries({ queryKey: keelKeys.entity(entityId) })
    },
  })
}

export interface LinkVariables {
  ids: readonly string[]
  /** The owner's $version (If-Match). */
  version?: string | null
}

/**
 * Many-to-many link / unlink on one owner object's collection. Refreshes the collection's rows and the owner (its $counts and
 * $version change).
 */
export const useLinkCollection = (ownerEntityId: string, ownerId: string, collection: string, mode: 'link' | 'unlink') => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({ ids, version }: LinkVariables) =>
      mode === 'link'
        ? client.link(ownerEntityId, ownerId, collection, ids, version)
        : client.unlink(ownerEntityId, ownerId, collection, ids, version),
    onSuccess: async () => {
      await Promise.all([
        invalidateOwned(queryClient, ownerEntityId, ownerId, collection),
        queryClient.invalidateQueries({ queryKey: keelKeys.object(ownerEntityId, ownerId) }),
      ])
    },
  })
}

/** The caller's saved variants of a list view (disabled: no request, e.g. nested lists). */
export const useVariants = (viewId: string, enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: keelKeys.variants(viewId),
    queryFn: ({ signal }) => client.variants(viewId, signal),
    enabled,
    staleTime: 60_000,
  })
}

export interface SaveVariantInput {
  /** Existing variant to update (If-Match its version), else a new one is created. */
  id?: string
  version?: number
  name: string
  isDefault?: boolean
  state: ViewVariantState
}

/** Creates or updates a variant; refreshes the view's variant list. */
export const useSaveVariant = (viewId: string) => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: async (input: SaveVariantInput): Promise<{ id: string; version: number }> => {
      const body = { name: input.name, isDefault: input.isDefault ?? false, state: input.state }
      if (input.id) return { id: input.id, ...(await client.updateVariant(viewId, input.id, body, input.version)) }
      return client.createVariant(viewId, body)
    },
    onSuccess: () => queryClient.invalidateQueries({ queryKey: keelKeys.variants(viewId) }),
  })
}

export const useDeleteVariant = (viewId: string) => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => client.deleteVariant(viewId, id),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: keelKeys.variants(viewId) }),
  })
}
