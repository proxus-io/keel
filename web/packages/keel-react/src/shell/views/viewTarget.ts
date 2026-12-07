import type { DetailOpenMode } from '../../settings/settings'

/** The kinds of model-driven views (the routes of `createKeelRoutes`, marked with `staticData.keelView`). */
export type ViewKind = 'list' | 'create' | 'detail'

/** A model-driven view location: what to render and where it lives in the URL. */
export interface ViewTarget {
  kind: ViewKind
  entityId: string
  /** The object's key (detail). */
  id?: string
  /** A named view (`?view=`). */
  viewId?: string
  pathname: string
  search: Record<string, unknown>
}

/** `staticData` of the keel routes. */
export interface KeelRouteStaticData {
  keelView?: ViewKind
}

const viewParam = (search: Record<string, unknown>): string | undefined =>
  typeof search.view === 'string' && search.view.length > 0 ? search.view : undefined

/** The view target of a matched keel route (null for any other route). */
export const viewTargetOf = (
  kind: ViewKind | undefined,
  params: Record<string, unknown>,
  pathname: string,
  search: Record<string, unknown>,
): ViewTarget | null => {
  const entityId = typeof params.entityId === 'string' ? params.entityId : undefined
  if (!kind || !entityId) return null
  const id = kind === 'detail' && typeof params.id === 'string' ? params.id : undefined
  if (kind === 'detail' && !id) return null
  return { kind, entityId, id, viewId: viewParam(search), pathname, search }
}

/** Opened from an owner's collection tab (`?from=`): such details always open as a page of their own. */
export const isFromOwner = (target: ViewTarget): boolean => target.search.from !== undefined && target.search.from !== null

/** Does the detail open mode show `target` (a detail or create form) next to its entity's list? */
export const hostsDetail = (mode: DetailOpenMode, target: ViewTarget): boolean =>
  mode !== 'page' && target.kind !== 'list' && !isFromOwner(target)

const stable = (search: Record<string, unknown>): string =>
  JSON.stringify(Object.keys(search).sort().map((k) => [k, search[k]]))

/** Identity of a location (path and search), e.g. to tell whether a navigation stays where it is. */
export const locationKey = (target: Pick<ViewTarget, 'pathname' | 'search'>): string => `${target.pathname}?${stable(target.search)}`
