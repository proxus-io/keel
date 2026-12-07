import { Anchor, Breadcrumbs, Text } from '@mantine/core'
import { Link } from '@tanstack/react-router'
import { useMeta, useObject } from '../../api/hooks'
import { useAncestors } from '../../api/treeHooks'
import type { EntityMeta, Row } from '../../api/types'
import { formatValue } from '../../format'
import { findEntity } from '../../model'
import { paths } from '../../shell/paths'

export interface DetailCrumbsProps {
  entity: EntityMeta
  /** Text of the last crumb (the object's title, or "New"). */
  current: string
  /** The owner this view was opened from (a collection tab), if any. */
  from: { entityId: string; id: string } | null
  /** The shown object (tree entities: its visible ancestors are listed between the list and the object). */
  objectId?: string
}

const displayText = (entity: EntityMeta, row: Row): string => {
  const member = entity.display ? entity.members.find((m) => m.name === entity.display) : undefined
  const raw = member ? row[member.name] : undefined
  if (member && raw !== undefined && raw !== null && raw !== '') return formatValue(raw, member.dataType, member)
  return entity.key ? String(row[entity.key] ?? '') : ''
}

/**
 * Breadcrumbs of a detail view: "<List> / <object>", or — when opened from an owner's collection tab —
 * "<Owner list> / <owner> / <object>" with a link back to the owner. Tree entities list the object's visible ancestors
 * ("<List> / <root> / .. / <parent> / <object>"), as far up as the caller can read.
 */
export function DetailCrumbs({ entity, current, from, objectId }: DetailCrumbsProps) {
  const meta = useMeta()
  const owner = from ? findEntity(meta.data, from.entityId) : undefined
  const parent = useObject(owner?.id ?? '', owner && from ? from.id : undefined)
  const ancestors = useAncestors(entity, from ? undefined : objectId)
  const key = entity.key

  if (!owner || !from) {
    return (
      <Breadcrumbs separator="/" fz="sm" data-testid="keel-breadcrumbs">
        <Anchor component={Link} to={paths.list(entity.id)} fz="sm">
          {entity.caption}
        </Anchor>
        {key
          ? (ancestors.data ?? []).map((row) => (
              <Anchor
                key={String(row[key])}
                component={Link}
                to={paths.detail(entity.id, String(row[key]))}
                fz="sm"
                data-testid="keel-tree-crumb"
              >
                {displayText(entity, row)}
              </Anchor>
            ))
          : null}
        <Text fz="sm">{current}</Text>
      </Breadcrumbs>
    )
  }

  const displayMember = owner.display ? owner.members.find((m) => m.name === owner.display) : undefined
  const raw = displayMember && parent.data ? parent.data[displayMember.name] : undefined
  const ownerText = raw === undefined || raw === null || raw === '' ? owner.caption : formatValue(raw, displayMember!.dataType, displayMember)
  return (
    <Breadcrumbs separator="/" fz="sm" data-testid="keel-breadcrumbs">
      <Anchor component={Link} to={paths.list(owner.id)} fz="sm">
        {owner.caption}
      </Anchor>
      <Anchor component={Link} to={paths.detail(owner.id, from.id)} fz="sm" data-testid="keel-parent-link">
        {ownerText}
      </Anchor>
      <Text fz="sm">{current}</Text>
    </Breadcrumbs>
  )
}
