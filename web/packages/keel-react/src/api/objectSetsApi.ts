import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useKeel } from '../context'
import { ifMatch, type KeelClient } from './client'
import type { Criteria, SortSpec } from './criteriaTypes'

/** One relation step of an object set's traversal (`direction` absent: whichever end the name denotes). */
export interface ObjectSetStep {
  relation: string
  direction?: 'out' | 'in'
}

export type ObjectSetScope = 'code' | 'tenant' | 'user'

/** An object set as `GET /api/object-sets` returns it: only sets the caller may see and evaluate (with the caller's permissions). */
export interface ObjectSetInfo {
  /** Null for code-declared sets (read-only). */
  id: string | null
  name: string
  /** Caption in the request's locale. */
  caption: string
  captions: Record<string, string>
  defaultCaption: string
  /** The entity the criteria apply to. */
  entity: string
  /** The entity of the set's objects (after the traversal). */
  targetEntity: string
  targetCaption: string
  scope: ObjectSetScope
  ownerId: string | null
  ownerName: string | null
  mine: boolean
  canEdit: boolean
  criteria: Criteria | null
  traverse: ObjectSetStep[]
  sort: SortSpec[]
  createdAt: string | null
  updatedAt: string | null
  version: number
}

export interface ObjectSetList {
  sets: ObjectSetInfo[]
  /** Whether the caller may create sets shared with the organization. */
  canShare: boolean
}

/** Body of `POST /api/object-sets` and `PUT /api/object-sets/{id}` (name, entity and scope cannot change on update). */
export interface ObjectSetInput {
  name: string
  caption: string
  captions?: Record<string, string>
  entity: string
  scope: 'user' | 'tenant'
  criteria: Criteria | null
  traverse?: ObjectSetStep[]
  sort?: SortSpec[]
}

export interface ObjectSetSaved {
  id: string
  name: string
  version: number
}

/** Set names: a letter, then letters, digits, `_`, `.`, `-` (at most 80). */
export const OBJECT_SET_NAME = /^\p{L}[\p{L}\p{N}_.-]{0,79}$/u

const seg = (value: string) => encodeURIComponent(value)

/** Object-set requests of a {@link KeelClient}. */
export const objectSetsApi = (client: KeelClient) => ({
  list: async (entity?: string, signal?: AbortSignal): Promise<ObjectSetList> =>
    (await client.send('GET', `/object-sets${entity ? `?entity=${seg(entity)}` : ''}`, undefined, signal)).json() as Promise<ObjectSetList>,
  count: async (name: string, signal?: AbortSignal): Promise<number> =>
    ((await (await client.send('GET', `/object-sets/${seg(name)}/count`, undefined, signal)).json()) as { count: number }).count,
  create: async (input: ObjectSetInput): Promise<ObjectSetSaved> =>
    (await client.send('POST', '/object-sets', input)).json() as Promise<ObjectSetSaved>,
  update: async (id: string, version: number, input: ObjectSetInput): Promise<ObjectSetSaved> =>
    (await client.send('PUT', `/object-sets/${seg(id)}`, input, undefined, ifMatch(String(version)))).json() as Promise<ObjectSetSaved>,
  remove: async (id: string, version: number): Promise<void> => {
    await client.send('DELETE', `/object-sets/${seg(id)}`, undefined, undefined, ifMatch(String(version)))
  },
})

export const objectSetKeys = {
  all: ['keel', 'object-sets'] as const,
  list: (entity: string | null) => ['keel', 'object-sets', 'list', entity ?? ''] as const,
  count: (name: string) => ['keel', 'object-sets', 'count', name] as const,
}

/** The caller's object sets (of one target entity when given). */
export const useObjectSets = (entity: string | null, enabled = true) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: objectSetKeys.list(entity),
    queryFn: ({ signal }) => objectSetsApi(client).list(entity ?? undefined, signal),
    enabled,
    staleTime: 30_000,
  })
}

/** Number of objects of a set the caller can read. */
export const useObjectSetCount = (name: string) => {
  const { client } = useKeel()
  return useQuery({
    queryKey: objectSetKeys.count(name),
    queryFn: ({ signal }) => objectSetsApi(client).count(name, signal),
    staleTime: 30_000,
    retry: false,
  })
}

export type ObjectSetWrite =
  | { kind: 'create'; input: ObjectSetInput }
  | { kind: 'update'; id: string; version: number; input: ObjectSetInput }
  | { kind: 'delete'; id: string; version: number }

/** Create / update / delete; every object-set query is refreshed afterwards (lists, counts, and rows filtered by a set). */
export const useWriteObjectSet = () => {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: async (write: ObjectSetWrite): Promise<ObjectSetSaved | null> => {
      const api = objectSetsApi(client)
      if (write.kind === 'create') return api.create(write.input)
      if (write.kind === 'update') return api.update(write.id, write.version, write.input)
      await api.remove(write.id, write.version)
      return null
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: objectSetKeys.all })
      await queryClient.invalidateQueries({ queryKey: ['keel', 'entity'] })
    },
  })
}
