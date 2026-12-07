import type { Query, QueryClient } from '@tanstack/react-query'
import type { MetaDocument, Row } from '../api/types'
import { VERSION } from '../api/types'
import { dirtyEditors, isEditingDirty } from './editing'
import type { LiveEvent } from './connect'

/** Query kinds under `['keel','entity',entityId, kind, …]` that a change of the entity makes stale (never `object` or `new`). */
const LIST_KINDS = new Set(['rows', 'groups', 'lookup', 'collection', 'history'])

/** What a batch of events invalidates (pure; see {@link planInvalidation}). */
export interface InvalidationPlan {
  /** Refetch every Keel entity query (reset). Dirty forms are left alone. */
  all: boolean
  /** Entities whose lists, groups, lookups, collections (as elements) and histories are stale. */
  lists: string[]
  /** Objects to refetch: `[entityId, id]`; `id: null` = every cached object of the entity. */
  objects: Array<[string, string | null]>
  /** Collections owned by these objects are stale (many-to-many links of the owner): `[ownerEntityId, ownerId | null]`. */
  owned: Array<[string, string | null]>
  /** Dirty forms to notify instead of refetching: `[entityId, id, op]`. */
  remote: Array<[string, string, 'update' | 'delete']>
}

/**
 * Plans the cache invalidation of a batch of events against the cached meta (references and collections) and the cached objects'
 * `$version`s:
 * <ul>
 * <li>the entity's lists / groups / lookups / collections / histories; lists of entities that reference it (lookup display columns);</li>
 * <li>owners whose collections contain the entity: their cached objects (`$counts`, aggregated parts);</li>
 * <li>changed objects, skipping those whose cached `$version` already equals the event's (the caller's own save in this tab);
 * `ids: null` considers every cached object of the entity;</li>
 * <li>an object open in a dirty form is never refetched: the form is notified (`remote`); entity-wide events leave it alone (a later
 * save gets the 409 conflict path).</li>
 * </ul>
 */
export function planInvalidation(
  events: readonly LiveEvent[],
  meta: MetaDocument | undefined,
  cachedVersion: (entityId: string, id: string) => string | null | undefined,
  isDirty: (entityId: string, id: string) => boolean = isEditingDirty,
): InvalidationPlan {
  const plan: InvalidationPlan = { all: false, lists: [], objects: [], owned: [], remote: [] }
  const lists = new Set<string>()
  const objects = new Map<string, [string, string | null]>()
  const owned = new Map<string, [string, string | null]>()
  const addObject = (entity: string, id: string | null) => objects.set(`${entity}\u0000${id ?? '*'}`, [entity, id])
  for (const event of events) {
    if (event.type === 'reset') {
      plan.all = true
      continue
    }
    const { entity, op, ids, versions } = event.change
    lists.add(entity)
    for (const e of meta?.entities ?? []) {
      if (e.members.some((m) => m.reference === entity)) lists.add(e.id)
      if (e.collections?.some((c) => c.entityId === entity)) addObject(e.id, null)
    }
    if (ids === null) {
      addObject(entity, null)
      if (op !== 'create') owned.set(`${entity}\u0000*`, [entity, null])
      continue
    }
    ids.forEach((id, i) => {
      if (op !== 'create') owned.set(`${entity}\u0000${id}`, [entity, id])
      if (op === 'create') return
      const version = versions?.[i]
      if (op === 'update' && version && cachedVersion(entity, id) === version) return
      if (isDirty(entity, id)) plan.remote.push([entity, id, op === 'delete' ? 'delete' : 'update'])
      else addObject(entity, id)
    })
  }
  plan.lists = [...lists]
  plan.objects = [...objects.values()]
  plan.owned = [...owned.values()]
  return plan
}

const objectId = (q: Query): [string, string] | null =>
  q.queryKey[3] === 'object' && typeof q.queryKey[2] === 'string' && typeof q.queryKey[4] === 'string' ? [q.queryKey[2], q.queryKey[4]] : null

/** Collection queries of a dirty owner are not refetched either (their rows feed the form's aggregated lines). */
const ownerDirty = (q: Query, isDirty: (e: string, id: string) => boolean) =>
  q.queryKey[3] === 'collection' && typeof q.queryKey[4] === 'string' && typeof q.queryKey[5] === 'string' && isDirty(q.queryKey[4], q.queryKey[5])

/** Applies a plan: active queries refetch, inactive ones are only marked stale (React Query's default `refetchType: 'active'`). */
export async function applyInvalidation(
  queryClient: QueryClient,
  plan: InvalidationPlan,
  isDirty: (entityId: string, id: string) => boolean = isEditingDirty,
): Promise<void> {
  for (const [entity, id, op] of plan.remote) for (const editor of dirtyEditors(entity, id)) editor.onRemoteChange(op)
  if (plan.all) {
    await queryClient.invalidateQueries({
      queryKey: ['keel', 'entity'],
      predicate: (q) => {
        if (q.queryKey[3] === 'new' || ownerDirty(q, isDirty)) return false
        const object = objectId(q)
        return !object || !isDirty(object[0], object[1])
      },
    })
    return
  }
  const lists = new Set(plan.lists)
  const objects = new Set(plan.objects.map(([e, id]) => `${e}\u0000${id ?? '*'}`))
  const owned = new Set(plan.owned.map(([e, id]) => `${e}\u0000${id ?? '*'}`))
  await queryClient.invalidateQueries({
    queryKey: ['keel', 'entity'],
    predicate: (q) => {
      const key = q.queryKey
      const entity = key[2] as string
      if (ownerDirty(q, isDirty)) return false
      if (lists.has(entity) && LIST_KINDS.has(key[3] as string)) return true
      if (key[3] === 'collection' && (owned.has(`${String(key[4])}\u0000${String(key[5])}`) || owned.has(`${String(key[4])}\u0000*`))) return true
      const object = objectId(q)
      if (!object || isDirty(object[0], object[1])) return false
      return objects.has(`${object[0]}\u0000${object[1]}`) || objects.has(`${object[0]}\u0000*`)
    },
  })
}

/** The `$version` of a cached object, if loaded. */
export const cachedVersionOf = (queryClient: QueryClient) => (entityId: string, id: string): string | null => {
  const row = queryClient.getQueryData<Row>(['keel', 'entity', entityId, 'object', id])
  const v = row?.[VERSION]
  return typeof v === 'string' ? v : null
}
