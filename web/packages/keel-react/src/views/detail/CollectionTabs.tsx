import { Button, Paper, Tabs } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconLink, IconUnlink } from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { errorMessage, KeelApiError } from '../../api/client'
import { useLinkCollection, useMeta, versionOf } from '../../api/hooks'
import type { CollectionMeta, CollectionSource, EntityMeta, Row } from '../../api/types'
import { canWriteObject } from '../../model'
import { childCreateSearch, collectionCount, entityCollections, fromParam } from '../../schema/collections'
import { paths } from '../../shell/paths'
import { ListView } from '../list/ListView'
import { LinkDialog } from './LinkDialog'
import { t } from '../../i18n/i18n'
import { formatNumber } from '../../format'

export interface CollectionTabsProps {
  /** The owner entity. */
  entity: EntityMeta
  /** The owner object's key. */
  id: string
  /** The loaded owner ($counts, $canWrite, $version). */
  object: Row
  /** A link / unlink failed with a concurrency conflict (the owner changed since it was loaded). */
  onConflict: () => void
}

/**
 * Non-aggregated collections of a loaded object as tabs labelled "Caption (count)": each tab is a nested ListView of the
 * collection's elements (sorting, filters, keyset paging, selection, the element's server actions). One-to-many tabs create
 * elements with the inverse prefilled; many-to-many tabs link and unlink targets when the owner may be written.
 */
export function CollectionTabs({ entity, id, object, onConflict }: CollectionTabsProps) {
  const meta = useMeta()
  const tabs = entityCollections(entity, meta.data).filter(({ collection }) => collection.kind !== 'aggregated')
  const [active, setActive] = useState<string | null>(null)
  if (tabs.length === 0) return null
  const current = tabs.some((t) => t.collection.name === active) ? active : tabs[0]!.collection.name

  return (
    <Paper withBorder radius="sm" p="md" data-testid="keel-collections">
      <Tabs value={current} onChange={setActive} keepMounted={false}>
        <Tabs.List aria-label={t('detail.collections', { entity: entity.caption })}>
          {tabs.map(({ collection }) => {
            const count = collectionCount(object, collection.name)
            return (
              <Tabs.Tab key={collection.id} value={collection.name} data-testid={`keel-tab-${collection.name}`} data-count={count}>
                {count === undefined ? collection.caption : `${collection.caption} (${formatNumber(count, 'int64')})`}
              </Tabs.Tab>
            )
          })}
        </Tabs.List>
        {tabs.map(({ collection, element }) => (
          <Tabs.Panel key={collection.id} value={collection.name} pt="sm">
            <CollectionPanel owner={entity} id={id} object={object} collection={collection} element={element} onConflict={onConflict} />
          </Tabs.Panel>
        ))}
      </Tabs>
    </Paper>
  )
}

export interface CollectionPanelProps {
  owner: EntityMeta
  id: string
  object: Row
  collection: CollectionMeta
  element: EntityMeta
  onConflict: () => void
}

/** One collection of a loaded owner: a nested ListView (one-to-many) or a link / unlink list (many-to-many). */
export function CollectionPanel({ owner, id, object, collection, element, onConflict }: CollectionPanelProps) {
  const navigate = useNavigate()
  const source: CollectionSource = { entityId: owner.id, id, collection: collection.name }
  const key = element.key
  const from = fromParam(owner.id, id)
  const openRow = key ? (row: Row) => void navigate({ to: paths.detail(element.id, String(row[key])), search: { from } }) : undefined

  if (collection.kind !== 'manyToMany') {
    const onNew =
      element.operations.create && key
        ? () => void navigate({ to: paths.create(element.id), search: childCreateSearch(collection, owner.id, id) })
        : undefined
    return (
      <ListView
        entity={element}
        nested={{
          source,
          caption: collection.caption,
          hiddenMembers: collection.inverse ? [collection.inverse] : [],
          onNew,
          onRowOpen: openRow,
        }}
      />
    )
  }
  return <ManyToManyPanel owner={owner} id={id} object={object} collection={collection} element={element} onConflict={onConflict} openRow={openRow} />
}

function ManyToManyPanel({ owner, id, object, collection, element, onConflict, openRow }: CollectionPanelProps & { openRow?: (row: Row) => void }) {
  const [linkOpen, setLinkOpen] = useState(false)
  const [linkError, setLinkError] = useState<unknown>(null)
  const link = useLinkCollection(owner.id, id, collection.name, 'link')
  const unlink = useLinkCollection(owner.id, id, collection.name, 'unlink')
  const canWrite = canWriteObject(owner, object)
  const key = element.key

  const conflict = (error: unknown) => {
    if (!(error instanceof KeelApiError) || !error.isConcurrencyConflict) return false
    onConflict()
    return true
  }

  const doLink = async (ids: string[]) => {
    setLinkError(null)
    try {
      const result = await link.mutateAsync({ ids, version: versionOf(object) })
      setLinkOpen(false)
      notifications.show({ color: 'green', title: t('collection.linked'), message: t('collection.linkedDetail', { count: result.affected, caption: collection.caption }) })
      return true
    } catch (error) {
      if (conflict(error)) {
        setLinkOpen(false)
        return false
      }
      setLinkError(error)
      return false
    }
  }

  const doUnlink = async (selected: readonly Row[], clear: () => void) => {
    if (!key) return
    try {
      const result = await unlink.mutateAsync({ ids: selected.map((r) => String(r[key])), version: versionOf(object) })
      clear()
      notifications.show({ color: 'green', title: t('collection.unlinked'), message: t('collection.unlinkedDetail', { count: result.affected, caption: collection.caption }) })
    } catch (error) {
      if (!conflict(error)) notifications.show({ color: 'red', title: t('collection.unlinkFailed'), message: errorMessage(error) })
    }
  }

  return (
    <>
      <ListView
        entity={element}
        nested={{
          source: { entityId: owner.id, id, collection: collection.name },
          caption: collection.caption,
          onRowOpen: openRow,
          selectable: canWrite && !!key,
          renderActions: canWrite
            ? (selected, clear) => (
                <>
                  <Button size="xs" variant="default" leftSection={<IconLink size={14} />} data-testid="keel-link"
                    onClick={() => {
                      setLinkError(null)
                      setLinkOpen(true)
                    }}>
                    {t('collection.link')}
                  </Button>
                  <Button size="xs" variant="default" color="red" leftSection={<IconUnlink size={14} />} data-testid="keel-unlink"
                    disabled={selected.length === 0} loading={unlink.isPending} onClick={() => void doUnlink(selected, clear)}>
                    {t('collection.unlink')}
                  </Button>
                </>
              )
            : undefined,
        }}
      />
      <LinkDialog
        opened={linkOpen}
        caption={collection.caption}
        target={element}
        linking={link.isPending}
        error={linkError}
        onClose={() => setLinkOpen(false)}
        onLink={doLink}
      />
    </>
  )
}
