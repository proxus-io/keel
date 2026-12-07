// The runtime dashboard viewer page: loads the record (GET /api/dashboards/{id}), owns time / refresh / variables / cross-filter
// state (synced to ?from=&to=&zone=&refresh=&var-x=&kiosk), renders the header and the canvas; kiosk mode drops the chrome,
// uses TV density, the dark scheme, a wake lock and an auto-hidden cursor. Routes (the builder track) mount this component.

import { ActionIcon, Button, Group, Loader, Stack, Tooltip } from '@mantine/core'
import { IconPencil, IconX } from '@tabler/icons-react'
import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState, type ReactNode } from 'react'
import { useMeta } from '../../api/hooks'
import { t } from '../../i18n/i18n'
import { useLiveStatus } from '../../live/LiveUpdates'
import { findEntity } from '../../model'
import { ViewProblem } from '../../views/common/ProblemAlert'
import { hasBusinessZone } from '../../views/trend/zoneMode'
import { dashPaths } from '../builder/dashPaths'
import { useDashboardRecord } from '../data/api'
import { useDashNavigate } from '../widgets/links'
import { isDashboardDataKey, type CrossFilter } from '../data/requests'
import type { DashboardDoc } from '../model/doc'
import type { DashboardRecord } from '../model/wire'
import { CrossFilterChip, DashboardHeader } from './DashboardHeader'
import { DashboardCanvas } from './DashboardCanvas'
import { useForcedScheme, useIdle, useWakeLock } from './kiosk'
import { parseViewerSearch, replaceSearch, viewerSearch, type ViewerUrlState } from './urlState'
import { VariablesBar } from './VariablesBar'
import { ObjectPicker } from '../builder/pickers'
import { useContextObject } from './contextObject'
import type { PickedTime } from './TimeRangeControl'

export interface RuntimeDashboardPageProps {
  id: string
  /** Start in kiosk mode (also `?kiosk` in the URL). */
  kiosk?: boolean
  /** Extra header buttons of the host (e.g. the builder's Edit). */
  actions?: ReactNode
}

const initialUrl = (): ViewerUrlState => parseViewerSearch(typeof window === 'undefined' ? '' : window.location.search)

/** Entities a dashboard reads (business-zone switch, live indicator). */
const queriedEntities = (doc: DashboardDoc): string[] =>
  [...new Set(Object.values(doc.elements).flatMap((w) => (w.queries ?? []).flatMap((q) => ('entity' in q && q.entity ? [q.entity] : []))))]

const hasLive = (doc: DashboardDoc): boolean => Object.values(doc.elements).some((w) => (w.queries ?? []).some((q) => 'live' in q && !!q.live))

/** The viewer of one loaded record (exported for hosts that already hold the record, and for tests). */
export function DashboardViewer({ record, kiosk: kioskProp = false, actions, url = initialUrl }: {
  record: DashboardRecord
  kiosk?: boolean
  actions?: ReactNode
  url?: () => ViewerUrlState
}) {
  const doc = record.doc
  const meta = useMeta()
  const queryClient = useQueryClient()
  const liveStatus = useLiveStatus()
  const [start] = useState(url)
  const [time, setTime] = useState<PickedTime>(() => ({
    from: start.from ?? doc.time.from,
    ...((start.from ? start.to : doc.time.to) ? { to: (start.from ? start.to : doc.time.to)! } : {}),
    ...((start.zone ?? doc.time.zone) ? { zone: (start.zone ?? doc.time.zone)! } : {}),
  }))
  const [refresh, setRefresh] = useState(() => start.refresh ?? doc.time.refresh ?? 0)
  const [selected, setSelected] = useState<Record<string, string[]>>({})
  const [effective, setEffective] = useState<Record<string, string[]>>({})
  const [crossFilter, setCrossFilter] = useState<CrossFilter | null>(null)
  const [kiosk, setKiosk] = useState(kioskProp || start.kiosk)
  const [refreshing, setRefreshing] = useState(false)
  const idle = useIdle(kiosk)
  useWakeLock(kiosk)
  useForcedScheme(kiosk ? (doc.kiosk?.theme ?? 'dark') : null)

  const variables = doc.variables ?? []
  const contextObject = useContextObject(doc)
  const context = contextObject.entity && contextObject.id ? { entity: contextObject.entity, id: contextObject.id } : undefined
  const ready = variables.every((v) => effective[v.name] !== undefined) && contextObject.settled
  const urlVariables = JSON.stringify(Object.fromEntries(variables.map((v) => [v.name, selected[v.name] ?? start.variables[v.name] ?? []])))
  useEffect(() => {
    replaceSearch(viewerSearch({
      from: time.from, to: time.to, zone: time.zone, refresh: refresh !== (doc.time.refresh ?? 0) ? refresh : undefined,
      variables: Object.fromEntries(Object.entries(JSON.parse(urlVariables) as Record<string, string[]>).filter(([, v]) => v.length > 0)),
      kiosk,
    }, typeof window === 'undefined' ? '' : window.location.search))
  }, [time.from, time.to, time.zone, refresh, urlVariables, kiosk, doc.time.refresh])

  useEffect(() => {
    if (!kiosk) return
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && setKiosk(false)
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [kiosk])

  const refreshNow = () => {
    setRefreshing(true)
    void queryClient.invalidateQueries({ predicate: (q) => isDashboardDataKey(q.queryKey) }).finally(() => setRefreshing(false))
  }
  const business = queriedEntities(doc).some((e) => hasBusinessZone(findEntity(meta.data, e)))
  const live = hasLive(doc) && liveStatus === 'connected'
  const filterLabel = (f: CrossFilter) => {
    const entity = findEntity(meta.data, f.entity)
    return entity?.members.find((m) => m.name === f.field)?.caption ?? f.field
  }

  const canvas = ready ? (
    <DashboardCanvas key={context?.id ?? ''} doc={doc} hiddenElements={record.hiddenElements} variables={effective} context={context} time={time} kiosk={kiosk} refresh={refresh}
      crossFilter={crossFilter} onCrossFilter={setCrossFilter}
      onTimeChange={doc.time.editable === false ? undefined : (range) => setTime((tm) => ({ ...range, ...(tm.zone ? { zone: tm.zone } : {}) }))} />
  ) : (
    <Group justify="center" p="xl"><Loader size="sm" aria-label={t('common.loading')} /></Group>
  )

  return (
    <div className="keel-dash-page" data-kiosk={kiosk || undefined} data-density={kiosk ? (doc.kiosk?.density ?? 'tv') : 'normal'} data-idle={idle || undefined}
      data-testid="keel-dash-page" data-dashboard={record.id}>
      {kiosk ? (
        <Tooltip label={t('dashview.kiosk.exit')}>
          <ActionIcon className="keel-dash-kiosk-exit" variant="filled" color="dark" radius="xl" size="lg" onClick={() => setKiosk(false)} aria-label={t('dashview.kiosk.exit')}
            data-testid="keel-dash-kiosk-exit">
            <IconX size={18} />
          </ActionIcon>
        </Tooltip>
      ) : null}
      <Stack gap="sm" display={kiosk ? 'none' : undefined}>
        <DashboardHeader doc={doc} time={time} onTime={setTime} refresh={refresh} onRefresh={setRefresh} onRefreshNow={refreshNow} refreshing={refreshing}
          live={live} business={business} onKiosk={() => setKiosk(true)} actions={actions} />
        {variables.length > 0 || crossFilter || contextObject.entity ? (
          <Group gap="sm" align="flex-end" wrap="wrap" className="keel-dash-filters">
            {contextObject.entity ? (
              <div data-testid="keel-dash-context">
                <ObjectPicker entityId={contextObject.entity} value={contextObject.id ? [contextObject.id] : []} onChange={(ids) => contextObject.choose(ids[0] ?? null)}
                  label={findEntity(meta.data, contextObject.entity)?.caption ?? contextObject.entity} />
              </div>
            ) : null}
            <VariablesBar variables={variables} selected={selected} urlValues={start.variables} effective={effective}
              onSelect={(name, values) => setSelected((s) => ({ ...s, [name]: values }))}
              onEffective={(name, values) => setEffective((e) => (JSON.stringify(e[name]) === JSON.stringify(values) ? e : { ...e, [name]: values }))} />
            {crossFilter ? <CrossFilterChip filter={crossFilter} label={filterLabel(crossFilter)} onClear={() => setCrossFilter(null)} /> : null}
          </Group>
        ) : null}
      </Stack>
      {canvas}
    </div>
  )
}

/** The runtime dashboard `id` (route component; `kiosk` starts in TV mode). */
export function RuntimeDashboardPage({ id, kiosk, actions }: RuntimeDashboardPageProps) {
  const record = useDashboardRecord(id)
  const navigate = useDashNavigate()
  if (record.isPending) {
    return (
      <Group justify="center" mt="xl" data-testid="keel-dash-page-loading">
        <Loader size="sm" aria-label={t('common.loading')} />
      </Group>
    )
  }
  if (record.isError) return <ViewProblem error={record.error} />
  return <DashboardViewer key={`${record.data.id}:${record.data.version ?? ''}`} record={record.data} kiosk={kiosk} actions={(
    <>
      {actions}
      {record.data.canEdit && record.data.kind !== 'code' ? (
        <Button size="xs" variant="default" leftSection={<IconPencil size={14} />} onClick={() => navigate({ kind: 'route', to: dashPaths.edit(record.data.id) })}
          data-testid="keel-dash-edit">
          {t('dashview.edit')}
        </Button>
      ) : null}
    </>
  )} />
}

/** A runtime dashboard as the app's start page (`ui.startPage` = `dash-{uuid}`): `fallback` when it is gone or no longer visible. */
export function RuntimeStartDashboard({ id, fallback }: { id: string; fallback: ReactNode }) {
  const record = useDashboardRecord(id)
  if (record.isPending) {
    return (
      <Group justify="center" mt="xl" data-testid="keel-dash-page-loading">
        <Loader size="sm" aria-label={t('common.loading')} />
      </Group>
    )
  }
  if (record.isError) return <>{fallback}</>
  return <RuntimeDashboardPage id={id} />
}

/** Kiosk / TV route component: the dashboard without chrome (Esc or the corner button leaves kiosk mode). */
export function KioskDashboardPage({ id }: { id: string }) {
  return <RuntimeDashboardPage id={id} kiosk />
}
