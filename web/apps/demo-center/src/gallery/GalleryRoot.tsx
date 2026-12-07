import { createKeelRoutes, KeelClient, KeelProvider, KeelShell, KeelThemeProvider } from '@keel/react'
import { Group, localStorageColorSchemeManager, Text, type MantineColorScheme } from '@mantine/core'
import { Notifications } from '@mantine/notifications'
import { IconLayoutDashboard } from '@tabler/icons-react'
import { createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router'
import { useState } from 'react'
import { theme } from '../theme'
import { ControlsPage } from './ControlsPage'
import { ThemesDemo } from '../embed/ThemesDemo'
import { DialogPage } from './DialogPage'
import { galleryFetch } from './mockApi'

/**
 * Dev-only component gallery (`/gallery/...`, `npm run dev:demo`): Keel's shell, list and detail views over a fake API (./mockApi) and
 * every Mantine control Keel uses, under any theme preset, without a server. `?preset=<id>&scheme=light|dark` pick the initial theme;
 * the header's theme menu switches live. Used to compare presets side by side (screenshots: see README "Themes and branding").
 */
const params = new URLSearchParams(window.location.search)
const initialPreset = params.get('preset') ?? 'default'
const initialScheme = (params.get('scheme') as MantineColorScheme | null) ?? 'light'
const shell = params.get('shell') !== '0'

const rootRoute = createRootRoute({
  component: function GalleryLayout() {
    if (!shell) return <Outlet />
    return (
      <KeelShell
        brand={
          <Group gap={6} wrap="nowrap">
            <IconLayoutDashboard size={20} aria-hidden />
            <Text fw={700} fz="sm">
              Keel Gallery
            </Text>
          </Group>
        }
      >
        <Outlet />
      </KeelShell>
    )
  },
})
const controlsRoute = createRoute({ getParentRoute: () => rootRoute, path: '/controls', component: ControlsPage })
const dialogRoute = createRoute({ getParentRoute: () => rootRoute, path: '/dialog', component: DialogPage })
const themesRoute = createRoute({ getParentRoute: () => rootRoute, path: '/themes', component: ThemesDemo })

export function GalleryRoot() {
  const [router] = useState(() =>
    createRouter({ routeTree: rootRoute.addChildren([controlsRoute, dialogRoute, themesRoute, ...createKeelRoutes(rootRoute)]), basepath: '/gallery', defaultPreload: false }),
  )
  const [client] = useState(() => new KeelClient({ baseUrl: '/api', fetch: galleryFetch }))
  const [schemes] = useState(() => localStorageColorSchemeManager({ key: 'keel-gallery-color-scheme' }))
  return (
    <KeelThemeProvider theme={theme} defaultPreset={initialPreset} defaultColorScheme={initialScheme} colorSchemeManager={schemes} storageKey="keel-gallery.theme">
      <Notifications position="top-right" limit={4} />
      <KeelProvider client={client} branding={false} live={false} user={{ id: 'gallery', name: 'Gallery' }} locale="en">
        <RouterProvider router={router} />
      </KeelProvider>
    </KeelThemeProvider>
  )
}
