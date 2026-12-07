import { Box, Center, Drawer, Text } from '@mantine/core'
import { useLocalStorage, useMediaQuery } from '@mantine/hooks'
import { useRef, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react'
import type { EntityMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import type { DetailOpenMode } from '../../settings/settings'
import { EntityDetailView, EntityListView, WithEntity } from '../routes'
import type { ViewTarget } from './viewTarget'

/** Width (em) from which the split view shows the list and the details side by side; narrower screens fall back to pages. */
export const SPLIT_MIN_WIDTH_EM = 62

const detailKey = (entity: EntityMeta, target: ViewTarget) => `${entity.id}:${target.id ?? 'new'}:${target.viewId ?? ''}`

function Detail({ entity, target }: { entity: EntityMeta; target: ViewTarget }) {
  return <EntityDetailView key={detailKey(entity, target)} entity={entity} id={target.id} viewId={target.viewId} />
}

/** One view of a location, as its route would render it (a list, a create form or an object's form). */
export function TargetView({ target }: { target: ViewTarget }) {
  return (
    <WithEntity entityId={target.entityId}>
      {(entity) =>
        target.kind === 'list' ? (
          <EntityListView key={`${entity.id}:${target.viewId ?? ''}`} entity={entity} viewId={target.viewId} />
        ) : (
          <Detail entity={entity} target={target} />
        )
      }
    </WithEntity>
  )
}

export interface MasterDetailProps {
  /** The list (it stays mounted while details open and close). */
  list: ViewTarget
  /** The open detail or create form of the list's entity, if any. */
  detail: ViewTarget | null
  mode: Exclude<DetailOpenMode, 'page'>
  /** Closes the detail (navigates back to the list; the unsaved-changes guard applies). */
  onClose: () => void
}

/**
 * A list with its details: `drawer` opens them in a right-side drawer over the list, `split` shows both side by side (resizable) on wide
 * screens and falls back to one page at a time on narrow ones. The list keeps its state (filters, scroll, selection) while details
 * open, close and change.
 */
export function MasterDetail({ list, detail, mode, onClose }: MasterDetailProps) {
  const wide = useMediaQuery(`(min-width: ${SPLIT_MIN_WIDTH_EM}em)`, true, { getInitialValueInEffect: false })
  return (
    <WithEntity entityId={list.entityId}>
      {(entity) => {
        const listView = <EntityListView key={`${entity.id}:${list.viewId ?? ''}`} entity={entity} viewId={list.viewId} />
        const detailView = detail ? <Detail entity={entity} target={detail} /> : null
        if (mode === 'split') {
          if (!wide) return detailView ?? listView
          return (
            <SplitPane
              left={listView}
              right={
                detailView ?? (
                  <Center mih={200}>
                    <Text c="dimmed" fz="sm">
                      {t('detail.splitEmpty')}
                    </Text>
                  </Center>
                )
              }
            />
          )
        }
        return (
          <>
            {listView}
            <Drawer
              opened={!!detail}
              onClose={onClose}
              position="right"
              size="min(760px, 100%)"
              padding="sm"
              closeButtonProps={{ 'aria-label': t('detail.drawerClose') }}
              data-testid="keel-detail-drawer"
            >
              {detailView}
            </Drawer>
          </>
        )
      }}
    </WithEntity>
  )
}

/** Two panes with a draggable (and keyboard-adjustable) divider; the list's share is kept on this device. */
export function SplitPane({ left, right }: { left: ReactNode; right: ReactNode }) {
  const [share, setShare] = useLocalStorage({ key: 'keel.split.share', defaultValue: 45 })
  const container = useRef<HTMLDivElement>(null)
  const clamp = (value: number) => Math.min(75, Math.max(25, Math.round(value)))
  const onPointerDown = (e: PointerEvent<HTMLDivElement>) => {
    const box = container.current?.getBoundingClientRect()
    if (!box) return
    e.currentTarget.setPointerCapture(e.pointerId)
    const move = (ev: globalThis.PointerEvent) => setShare(clamp(((ev.clientX - box.left) / box.width) * 100))
    const up = () => {
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', up)
    }
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', up)
  }
  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if (e.key === 'ArrowLeft') setShare((s) => clamp(s - 5))
    else if (e.key === 'ArrowRight') setShare((s) => clamp(s + 5))
    else return
    e.preventDefault()
  }
  return (
    <Box ref={container} className="keel-split" data-testid="keel-split">
      <Box className="keel-split-pane" style={{ flexBasis: `${share}%` }} data-testid="keel-split-list">
        {left}
      </Box>
      <div
        className="keel-split-divider"
        role="separator"
        aria-orientation="vertical"
        aria-label={t('detail.splitResize')}
        aria-valuenow={share}
        aria-valuemin={25}
        aria-valuemax={75}
        tabIndex={0}
        onPointerDown={onPointerDown}
        onKeyDown={onKeyDown}
      />
      <Box className="keel-split-pane keel-split-detail" data-testid="keel-split-detail">
        {right}
      </Box>
    </Box>
  )
}
