// Route components of runtime dashboards (mounted by shell/routes.tsx): list page, viewer (lazy: the viewer track's page), builder.

import { Group, Loader } from '@mantine/core'
import { useParams, useSearch } from '@tanstack/react-router'
import { lazy, Suspense, useEffect } from 'react'
import { t } from '../../i18n/i18n'
import { DashboardBuilderPage, NewDashboardPage } from './DashboardBuilderPage'
import { touchRecent } from './model/prefs'

export { DashboardsListPage } from './list/DashboardsListPage'

const RuntimeDashboardPage = lazy(() => import('../view/RuntimeDashboardPage').then((m) => ({ default: m.RuntimeDashboardPage })))

const fallback = (
  <Group justify="center" mt="xl">
    <Loader size="sm" aria-label={t('common.loading')} />
  </Group>
)

/** `/_keel/d/$id` (`?kiosk`): the viewer; remembers the dashboard as recently opened (navigation order). */
export function RuntimeDashboardRoute() {
  const { id } = useParams({ strict: false }) as { id: string }
  const search = useSearch({ strict: false }) as Record<string, unknown>
  const kiosk = search.kiosk !== undefined && search.kiosk !== false && search.kiosk !== 'false'
  useEffect(() => touchRecent(id), [id])
  return (
    <Suspense fallback={fallback}>
      <RuntimeDashboardPage key={id} id={id} kiosk={kiosk} />
    </Suspense>
  )
}

/** `/_keel/d/$id/edit`. */
export function DashboardEditRoute() {
  const { id } = useParams({ strict: false }) as { id: string }
  return <DashboardBuilderPage key={id} id={id} />
}

/** `/_keel/d/new` (`?template=`). */
export function NewDashboardRoute() {
  const search = useSearch({ strict: false }) as Record<string, unknown>
  const template = typeof search.template === 'string' ? search.template : undefined
  return <NewDashboardPage key={template ?? ''} template={template} />
}
