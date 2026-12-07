import { useHotkeys } from '@mantine/hooks'
import { useNavigate, useRouter } from '@tanstack/react-router'
import { useCallback, useEffect, useLayoutEffect, useReducer, useRef, useState, type ReactNode } from 'react'
import { useMeta } from '../../api/hooks'
import { useKeel } from '../../context'
import { findEntity } from '../../model'
import type { DetailOpenMode } from '../../settings/settings'
import { UnsavedChangesDialog } from '../../views/detail/UnsavedChangesDialog'
import { nextActive, parseTabs, replacesTabContent, serializeTabs, tabsReducer, type TabsAction, type TabsState, type ViewTab } from './tabsModel'
import { TabStrip } from './TabStrip'
import { ViewHostProvider, type NextLocation, type ViewGuard } from './ViewHost'
import { MasterDetail, TargetView } from './ViewRenderer'
import { viewTargetOf, type KeelRouteStaticData, type ViewTarget } from './viewTarget'

const storageKeyOf = (userId: string | undefined) => `keel.tabs.v1:${userId ?? 'anonymous'}`

const readTabs = (key: string): TabsState => {
  try {
    return parseTabs(globalThis.sessionStorage?.getItem(key) ?? null)
  } catch {
    return parseTabs(null)
  }
}

export interface TabsAreaProps {
  /** The current location's view (null: another page, shown by `children`). */
  current: ViewTarget | null
  mode: DetailOpenMode
  maxTabs: number
  /** The routed page (rendered while no view tab is active). */
  children: ReactNode
}

interface PanelProps {
  tab: ViewTab
  mode: DetailOpenMode
  guards: Map<string, ViewGuard>
  dispatch: (action: TabsAction) => void
  blocks: (key: string, next: NextLocation) => boolean
  onCloseDetail: (tab: ViewTab) => void
}

/** One tab's content, kept mounted while the tab is open (inactive tabs keep their form values, filters and scroll positions). */
function TabPanel({ tab, mode, guards, dispatch, blocks, onCloseDetail }: PanelProps) {
  const key = tab.key
  const report = useCallback(
    (guard: ViewGuard | null) => {
      if (guard) guards.set(key, guard)
      else guards.delete(key)
      dispatch({ type: 'dirty', key, dirty: !!guard?.dirty })
      dispatch({ type: 'caption', key, caption: guard?.title })
    },
    [key, guards, dispatch],
  )
  const host = { search: tab.target.search, blocks: (next: NextLocation) => blocks(key, next), report }
  const detail = tab.kind === 'list' && tab.target.kind !== 'list' ? tab.target : null
  return (
    <ViewHostProvider value={host}>
      {tab.kind === 'list' && tab.list && mode !== 'page' ? (
        <MasterDetail list={tab.list} detail={detail} mode={mode} onClose={() => onCloseDetail(tab)} />
      ) : (
        <TargetView target={tab.target} />
      )}
    </ViewHostProvider>
  )
}

/**
 * The tabbed shell (setting `ui.viewStrategy: tabs`): every list and form opens in a tab of its own (a detail opened from a list in the
 * drawer / split modes stays in the list's tab). The URL shows the active tab, so deep links and reloads keep working; the open tabs are
 * kept per user in sessionStorage. Inactive tabs stay mounted but hidden, so unsaved edits, filters and scroll positions survive tab
 * switches. Closing a tab with unsaved changes asks Save / Don't save / Cancel; the oldest clean tab is closed beyond `maxTabs`.
 * Keyboard: Alt+W closes the active tab, Alt+PageDown / Alt+PageUp switch to the next / previous tab.
 */
export function TabsArea({ current, mode, maxTabs, children }: TabsAreaProps) {
  const { user } = useKeel()
  const storageKey = storageKeyOf(user?.id)
  const [state, dispatch] = useReducer(tabsReducer, storageKey, readTabs)
  const router = useRouter()
  const navigate = useNavigate()
  const meta = useMeta()
  const guards = useRef(new Map<string, ViewGuard>()).current
  const stateRef = useRef(state)
  const lastAction = useRef('PUSH')
  const [mounted, setMounted] = useState<ReadonlySet<string>>(() => new Set())
  const [pending, setPending] = useState<string[]>([])
  const [saving, setSaving] = useState(false)
  const scrolls = useRef(new Map<string, number>())

  useEffect(() => {
    stateRef.current = state
    try {
      globalThis.sessionStorage?.setItem(storageKey, serializeTabs(state))
    } catch {
      // storage unavailable: tabs last for this page
    }
  }, [state, storageKey])
  useEffect(() => router.history.subscribe(({ action }: { action: { type: string } }) => void (lastAction.current = action.type)), [router])

  const currentKey = current ? `${current.kind}|${current.pathname}|${JSON.stringify(current.search)}` : ''
  useLayoutEffect(() => {
    dispatch({ type: 'navigate', target: current, replace: lastAction.current === 'REPLACE', mode, maxTabs })
    // `currentKey` is the content of `current`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [currentKey, mode, maxTabs])

  // Tabs are mounted when first shown (restored tabs stay unmounted until activated) and stay mounted while open.
  const active = state.active
  if (active !== null && !mounted.has(active)) setMounted(new Set([...mounted, active]))

  // Each tab keeps its own window scroll position.
  const previous = useRef<string | null>(null)
  useLayoutEffect(() => {
    if (previous.current !== null) scrolls.current.set(previous.current, window.scrollY)
    previous.current = active
    window.scrollTo({ top: active !== null ? (scrolls.current.get(active) ?? 0) : 0 })
  }, [active])

  const go = (target: ViewTarget | null, ignoreBlocker = false) =>
    void navigate({ to: target ? target.pathname : '/', search: (target?.search ?? {}) as never, ignoreBlocker })

  const close = (keys: string[]) => {
    const now = stateRef.current
    if (keys.length === 0) return
    const wasActive = now.active !== null && keys.includes(now.active)
    const next = nextActive(now, keys)
    dispatch({ type: 'close', keys })
    for (const k of keys) {
      guards.delete(k)
      scrolls.current.delete(k)
    }
    if (wasActive) go(now.tabs.find((t) => t.key === next)?.target ?? null, true)
  }
  const requestClose = (keys: string[]) => {
    const now = stateRef.current
    const dirty = keys.filter((k) => now.tabs.find((t) => t.key === k)?.dirty)
    close(keys.filter((k) => !dirty.includes(k)))
    setPending(dirty)
  }

  const routeKind = useCallback(
    (routeId: string) => (router.routesById as Record<string, { options?: { staticData?: KeelRouteStaticData } }>)[routeId]?.options?.staticData?.keelView,
    [router],
  )
  const blocks = useCallback(
    (key: string, next: NextLocation) => {
      const target = viewTargetOf(routeKind(next.routeId), next.params, next.pathname, next.search)
      return target !== null && replacesTabContent(stateRef.current, key, target, mode)
    },
    [routeKind, mode],
  )
  const onCloseDetail = (tab: ViewTab) => go(tab.list ?? null)

  const step = (delta: number) => {
    const tabs = stateRef.current.tabs
    if (tabs.length === 0) return
    const index = tabs.findIndex((t) => t.key === stateRef.current.active)
    go(tabs[(index + delta + tabs.length) % tabs.length]!.target)
  }
  useHotkeys(
    [
      ['alt+w', () => (stateRef.current.active ? requestClose([stateRef.current.active]) : undefined), { usePhysicalKeys: true }],
      ['alt+pagedown', () => step(1), { usePhysicalKeys: true }],
      ['alt+pageup', () => step(-1), { usePhysicalKeys: true }],
    ],
    [],
  )

  const confirming = state.tabs.find((t) => t.key === pending[0])
  const guard = confirming ? guards.get(confirming.key) : undefined
  const advance = () => setPending((p) => p.slice(1))
  const saveAndClose = async () => {
    if (!confirming) return
    setSaving(true)
    try {
      const saved = (await guard?.save()) ?? false
      if (saved) {
        close([confirming.key])
        advance()
      } else {
        setPending([]) // stay: the errors are shown on the form
        go(confirming.target)
      }
    } finally {
      setSaving(false)
    }
  }

  return (
    <>
      <TabStrip tabs={state.tabs} active={active} onActivate={(tab) => go(tab.target)} onClose={requestClose} />
      {state.tabs
        .filter((tab) => mounted.has(tab.key) || tab.key === active)
        .map((tab) => (
          <div
            key={tab.key}
            className="keel-tab-panel"
            data-inactive={tab.key !== active || undefined}
            data-active={tab.key === active || undefined}
            aria-hidden={tab.key !== active || undefined}
            inert={tab.key !== active}
            data-testid="keel-tab-panel"
          >
            <TabPanel tab={tab} mode={mode} guards={guards} dispatch={dispatch} blocks={blocks} onCloseDetail={onCloseDetail} />
          </div>
        ))}
      {active === null ? children : null}
      <UnsavedChangesDialog
        opened={!!confirming}
        entityCaption={confirming ? (findEntity(meta.data, confirming.entityId)?.caption ?? confirming.entityId) : ''}
        canSave={guard?.canSave ?? false}
        saving={saving}
        onStay={() => setPending([])}
        onDiscard={() => {
          if (confirming) close([confirming.key])
          advance()
        }}
        onSave={() => void saveAndClose()}
      />
    </>
  )
}
