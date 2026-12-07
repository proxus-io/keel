import { Group, Loader } from '@mantine/core'
import { createRoute, useParams, useSearch, type AnyRoute } from '@tanstack/react-router'
import type { ReactNode } from 'react'
import { useEntityMeta } from '../api/hooks'
import { KeelApiError } from '../api/client'
import type { EntityMeta } from '../api/types'
import { useKeel } from '../context'
import type { DetailViewProps, ListViewProps } from '../registry/registry'
import { ViewProblem } from '../views/common/ProblemAlert'
import { DetailView } from '../views/detail/DetailView'
import { ListView } from '../views/list/ListView'
import { t } from '../i18n/i18n'
import { SecurityPage } from '../admin/SecurityPage'
import { BrandingPage } from '../branding/BrandingPage'
import { SettingsPage } from '../settings/SettingsPage'
import { AccountPage } from '../users/AccountPage'
import { TenantsPage } from '../users/TenantsPage'
import { UserDetailPage } from '../users/UserDetailPage'
import { UsersPage } from '../users/UsersPage'
import { DashboardPage } from '../views/dashboard/DashboardView'
import { AlarmConsole } from '../alarms/AlarmConsole'
import { GraphExplorer } from '../views/graph/GraphExplorer'
import { ObjectSetsPage } from '../objectSets/ObjectSetsPage'
import { CalendarsPage } from '../calendar/CalendarsPage'
import { SchedulesPage } from '../schedules/SchedulesPage'
import { DashboardEditRoute, DashboardsListPage, NewDashboardRoute, RuntimeDashboardRoute } from '../dashboards/builder/DashboardRoutes'
import type { KeelRouteStaticData } from './views/viewTarget'

/** Renders `children` with the entity's metadata (loader, problem, or the same 404 as the server for unknown entities). */
export function WithEntity({ entityId, children }: { entityId: string; children: (entity: EntityMeta) => ReactNode }) {
  const { entity, isLoading, error } = useEntityMeta(entityId)
  if (isLoading) {
    return (
      <Group justify="center" mt="xl">
        <Loader size="sm" aria-label={t('common.loading')} />
      </Group>
    )
  }
  if (error) return <ViewProblem error={error} />
  // Unknown entity or one the caller may neither read nor create: same answer as the server (no existence oracle).
  if (!entity) return <ViewProblem error={new KeelApiError(404, { detail: t('shell.unknownEntity') }, 'Not found')} />
  return <>{children(entity)}</>
}

/** List view for an entity: the registered override ("<Entity>.ListView") wrapping the default, or the default. */
export function EntityListView({ entity, viewId }: ListViewProps) {
  const { registry } = useKeel()
  const Override = registry.viewFor<ListViewProps>(entity, 'ListView', viewId)
  if (!entity.operations.read) return <ViewProblem error={new KeelApiError(403, { detail: t('shell.cannotView', { entity: entity.caption }) }, 'Forbidden')} />
  return Override ? <Override entity={entity} viewId={viewId} Default={ListView} /> : <ListView entity={entity} viewId={viewId} />
}

/** Detail view for an entity: the registered override ("<Entity>.DetailView") wrapping the default, or the default. */
export function EntityDetailView(props: DetailViewProps) {
  const { registry } = useKeel()
  const Override = registry.viewFor<DetailViewProps>(props.entity, 'DetailView', props.viewId)
  return Override ? <Override {...props} Default={DetailView} /> : <DetailView {...props} />
}

/** `?view=<viewId>` selects a named view (unknown ids fall back to the default view). */
const useViewParam = (): string | undefined => {
  const search = useSearch({ strict: false }) as Record<string, unknown>
  return typeof search.view === 'string' && search.view.length > 0 ? search.view : undefined
}

function ListPage() {
  const { entityId } = useParams({ strict: false }) as { entityId: string }
  const view = useViewParam()
  return <WithEntity entityId={entityId}>{(entity) => <EntityListView key={`${entity.id}:${view ?? ''}`} entity={entity} viewId={view} />}</WithEntity>
}

function CreatePage() {
  const { entityId } = useParams({ strict: false }) as { entityId: string }
  const view = useViewParam()
  return <WithEntity entityId={entityId}>{(entity) => <EntityDetailView key={`${entity.id}:new:${view ?? ''}`} entity={entity} viewId={view} />}</WithEntity>
}

function DetailPage() {
  const { entityId, id } = useParams({ strict: false }) as { entityId: string; id: string }
  const view = useViewParam()
  return <WithEntity entityId={entityId}>{(entity) => <EntityDetailView key={`${entity.id}:${id}:${view ?? ''}`} entity={entity} id={id} viewId={view} />}</WithEntity>
}

function DashboardRoute() {
  const { dashboardId } = useParams({ strict: false }) as { dashboardId: string }
  return <DashboardPage dashboardId={dashboardId} />
}

function GraphPage() {
  const { entityId, id } = useParams({ strict: false }) as { entityId: string; id: string }
  return <WithEntity entityId={entityId}>{(entity) => <GraphExplorer key={`${entity.id}:${id}`} entity={entity} id={id} />}</WithEntity>
}

const view = (keelView: KeelRouteStaticData['keelView']) => ({ keelView }) as KeelRouteStaticData as never

/**
 * Model-driven routes under `parent`: /$entityId (ListView), /$entityId/new (create), /$entityId/$id (DetailView), the permission
 * debugger /_keel/security (administrators), the tenant branding page /_keel/branding, the settings page /_keel/settings,
 * dashboards /_keel/dashboards/$dashboardId, the alarm console /_keel/alarms, the graph explorer /_keel/graph/$entityId/$id, the object sets page /_keel/object-sets and the work calendars /_keel/calendars and the schedules /_keel/schedules,
 * runtime dashboards: the list /_keel/dashboards, the viewer /_keel/d/$id, the builder /_keel/d/$id/edit and /_keel/d/new. Static
 * segments ("new", "_keel/security") rank above the dynamic ones. The view routes carry `staticData.keelView`, so `KeelShell` can host
 * them in tabs, a drawer or a split view (the route components render them in the plain single-page mode).
 */
export const createKeelRoutes = (parent: AnyRoute) => {
  const list = createRoute({ getParentRoute: () => parent, path: '$entityId', component: ListPage, staticData: view('list') })
  const create = createRoute({ getParentRoute: () => parent, path: '$entityId/new', component: CreatePage, staticData: view('create') })
  const detail = createRoute({ getParentRoute: () => parent, path: '$entityId/$id', component: DetailPage, staticData: view('detail') })
  const security = createRoute({ getParentRoute: () => parent, path: '_keel/security', component: SecurityPage })
  const branding = createRoute({ getParentRoute: () => parent, path: '_keel/branding', component: BrandingPage })
  const settings = createRoute({ getParentRoute: () => parent, path: '_keel/settings', component: SettingsPage })
  const users = createRoute({ getParentRoute: () => parent, path: '_keel/users', component: UsersPage })
  const user = createRoute({ getParentRoute: () => parent, path: '_keel/users/$userId', component: UserDetailPage })
  const account = createRoute({ getParentRoute: () => parent, path: '_keel/account', component: AccountPage })
  const tenants = createRoute({ getParentRoute: () => parent, path: '_keel/tenants', component: TenantsPage })
  const dashboard = createRoute({ getParentRoute: () => parent, path: '_keel/dashboards/$dashboardId', component: DashboardRoute })
  const alarms = createRoute({ getParentRoute: () => parent, path: '_keel/alarms', component: AlarmConsole })
  const graph = createRoute({ getParentRoute: () => parent, path: '_keel/graph/$entityId/$id', component: GraphPage })
  const objectSets = createRoute({ getParentRoute: () => parent, path: '_keel/object-sets', component: ObjectSetsPage })
  const calendars = createRoute({ getParentRoute: () => parent, path: '_keel/calendars', component: CalendarsPage })
  const schedules = createRoute({ getParentRoute: () => parent, path: '_keel/schedules', component: SchedulesPage })
  const runtimeDashboards = createRoute({ getParentRoute: () => parent, path: '_keel/dashboards', component: DashboardsListPage })
  const runtimeNew = createRoute({ getParentRoute: () => parent, path: '_keel/d/new', component: NewDashboardRoute })
  const runtimeView = createRoute({ getParentRoute: () => parent, path: '_keel/d/$id', component: RuntimeDashboardRoute })
  const runtimeEdit = createRoute({ getParentRoute: () => parent, path: '_keel/d/$id/edit', component: DashboardEditRoute })
  return [list, create, detail, security, branding, settings, users, user, account, tenants, dashboard, alarms, graph, objectSets, calendars, schedules,
    runtimeDashboards, runtimeNew, runtimeView, runtimeEdit] as const
}
