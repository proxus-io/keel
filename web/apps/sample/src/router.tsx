import { createKeelRoutes, KeelShell } from '@keel/react'
import { Group, Text } from '@mantine/core'
import { IconBox } from '@tabler/icons-react'
import { createRootRouteWithContext, createRoute, createRouter, Outlet } from '@tanstack/react-router'
import type { User } from 'oidc-client-ts'
import { realmRoles, signOut } from './auth'
import { Home } from './Home'
import { UserMenu } from './UserMenu'

export interface RouterContext {
  user: User
}

const displayName = (user: User) => user.profile.preferred_username ?? user.profile.name ?? user.profile.sub

const rootRoute = createRootRouteWithContext<RouterContext>()({
  component: function Root() {
    const { user } = rootRoute.useRouteContext()
    return (
      <KeelShell
        brand={
          <Group gap={6} wrap="nowrap">
            <IconBox size={20} aria-hidden />
            <Text fw={700} fz="sm">
              Keel Sample
            </Text>
          </Group>
        }
        headerRight={<UserMenu name={displayName(user)} roles={realmRoles(user)} onSignOut={() => void signOut()} />}
      >
        <Outlet />
      </KeelShell>
    )
  },
})

const indexRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/',
  component: function Index() {
    const { user } = rootRoute.useRouteContext()
    return <Home userName={displayName(user)} roles={realmRoles(user)} />
  },
})

export const createAppRouter = (user: User) =>
  createRouter({
    routeTree: rootRoute.addChildren([indexRoute, ...createKeelRoutes(rootRoute)]),
    context: { user },
    defaultPreload: false,
  })
