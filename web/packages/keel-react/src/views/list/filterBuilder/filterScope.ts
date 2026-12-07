import { useMemo } from 'react'
import { useMeta } from '../../../api/hooks'
import type { EntityMeta, MetaDocument } from '../../../api/types'
import { findEntity } from '../../../model'
import type { FilterScope } from './filterTree'

/** The advanced filter's scope of `entity`: related conditions resolve their targets in `meta.entities`. */
export const filterScope = (meta: MetaDocument | undefined, entity: EntityMeta): FilterScope => ({
  entity,
  entityOf: (id) => (id === entity.id ? entity : findEntity(meta, id)),
})

/** {@link filterScope} over the cached /api/meta document. */
export const useFilterScope = (entity: EntityMeta): FilterScope => {
  const meta = useMeta().data
  return useMemo(() => filterScope(meta, entity), [meta, entity])
}
