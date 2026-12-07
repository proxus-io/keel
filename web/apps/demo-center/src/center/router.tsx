import { createRootRoute, createRoute, createRouter } from '@tanstack/react-router'
import { CenterLayout } from './CenterLayout'
import { FeaturePage } from './FeaturePage'
import { Home } from './Home'

export interface FeatureSearch {
  as?: string
  demo?: number
  tab?: string
}

const rootRoute = createRootRoute({ component: CenterLayout })

const homeRoute = createRoute({ getParentRoute: () => rootRoute, path: '/', component: Home })

export const featureRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/f/$featureId',
  validateSearch: (search: Record<string, unknown>): FeatureSearch => ({
    as: typeof search.as === 'string' && /^[a-z]+$/.test(search.as) ? search.as : undefined,
    demo: typeof search.demo === 'number' ? search.demo : Number.isInteger(Number(search.demo)) && search.demo !== undefined ? Number(search.demo) : undefined,
    tab: typeof search.tab === 'string' ? search.tab : undefined,
  }),
  component: FeaturePage,
})

export const createCenterRouter = () =>
  createRouter({ routeTree: rootRoute.addChildren([homeRoute, featureRoute]), defaultPreload: false })
