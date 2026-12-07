import { useMatches, useNavigate } from '@tanstack/react-router'
import { useState, type ReactNode } from 'react'
import { useUiSettings } from '../../settings/SettingsProvider'
import { paths } from '../paths'
import { TabsArea } from './TabsArea'
import { MasterDetail } from './ViewRenderer'
import { hostsDetail, locationKey, viewTargetOf, type KeelRouteStaticData, type ViewTarget } from './viewTarget'

/**
 * The model-driven view of the current location (a route of `createKeelRoutes`), or null for any other page. Path and search come from
 * the rendered match itself: while a navigation is pending the router's location is already the next one, and mixing the two would
 * describe a view that does not exist (e.g. the old detail at the new path).
 */
export function useCurrentViewTarget(): ViewTarget | null {
  const matches = useMatches()
  for (let i = matches.length - 1; i >= 0; i--) {
    const match = matches[i]!
    const kind = (match.staticData as KeelRouteStaticData | undefined)?.keelView
    if (kind) return viewTargetOf(kind, match.params as Record<string, unknown>, match.pathname, match.search as Record<string, unknown>)
  }
  return null
}

/** Single-page strategy with details in a drawer or split view: the list stays mounted while its details open and close. */
function SingleMasterArea({ current, mode }: { current: ViewTarget; mode: 'drawer' | 'split' }) {
  const navigate = useNavigate()
  const fallback: ViewTarget = { kind: 'list', entityId: current.entityId, pathname: paths.list(current.entityId), search: {} }
  const [master, setMaster] = useState<ViewTarget>(current.kind === 'list' ? current : fallback)
  // The list a detail belongs to: the last list shown for this entity (e.g. a named view), else the entity's default list.
  if (current.kind === 'list' && locationKey(current) !== locationKey(master)) setMaster(current)
  else if (current.kind !== 'list' && master.entityId !== current.entityId) setMaster(fallback)
  const list = current.kind === 'list' ? current : master.entityId === current.entityId ? master : fallback
  return (
    <MasterDetail
      key={`master:${list.entityId}:${list.viewId ?? ''}`}
      list={list}
      detail={current.kind === 'list' ? null : current}
      mode={mode}
      onClose={() => void navigate({ to: list.pathname, search: list.search as never })}
    />
  )
}

/**
 * The shell's main area: applies the view strategy (`ui.viewStrategy`: one page at a time, or tabs) and the detail open mode
 * (`ui.detailOpenMode`: page, drawer, split) to the model-driven routes. Any other route — and the plain single-page mode — renders the
 * routed `children` unchanged.
 */
export function KeelViewArea({ children }: { children: ReactNode }) {
  const ui = useUiSettings()
  const current = useCurrentViewTarget()
  if (ui.viewStrategy === 'tabs') {
    return (
      <TabsArea current={current} mode={ui.detailOpenMode} maxTabs={ui.maxTabs}>
        {children}
      </TabsArea>
    )
  }
  const mode = ui.detailOpenMode
  if (current && mode !== 'page' && (current.kind === 'list' || hostsDetail(mode, current))) return <SingleMasterArea current={current} mode={mode} />
  return <>{children}</>
}
