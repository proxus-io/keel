import { createKeelRoutes, KeelProvider, KeelShell, ScheduleDialogHost, ViewAsBanner } from '@keel/react'
import { Box, Center, Group, Text } from '@mantine/core'
import { IconSchool } from '@tabler/icons-react'
import { createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router'
import { useEffect, useState } from 'react'
import { personaToken } from '../auth/personas'
import { config } from '../config'
import { createAppRegistry } from '../registry'
import { registerDemoPaletteCommands } from './paletteCommands'
import { startReadySignal } from './readySignal'
import { McpInspector } from './McpInspector'
import { SchedulesDemo } from './SchedulesDemo'
import { SemanticsDemo } from './SemanticsDemo'
import { ThemesDemo } from './ThemesDemo'
import { FormatsDemo } from './FormatsDemo'

// Read once when the frame loads: navigations inside the frame replace the search, the frame keeps its shell and settings mode.
let shellOnLoad: boolean | null = null
const withShell = () => (shellOnLoad ??= new URLSearchParams(window.location.search).get('shell') === '1')
const liveParam = () => new URLSearchParams(window.location.search).get('live') === '1'
// Demos show one page at a time unless they opt into the persona's stored settings (`?settings=server`, feature ui.show-strategies).
// An explicit EN / TR choice in the shell (localStorage keel.locale, see center/i18n.tsx) beats a language the persona saved on the
// server; with Auto the persona's settings and locale claim decide.
const shellLocale = (): string | null => {
  try {
    const stored = localStorage.getItem('keel.locale')
    return stored === 'en' || stored === 'tr' ? stored : null
  } catch {
    return null
  }
}
const PINNED_VIEWS = {
  force: { 'ui.viewStrategy': 'single', 'ui.detailOpenMode': 'page', ...(shellLocale() ? { 'ui.locale': shellLocale()! } : {}) },
}
let serverSettingsOnLoad: boolean | null = null
const settingsParam = () =>
  (serverSettingsOnLoad ??= new URLSearchParams(window.location.search).get('settings') === 'server') ? undefined : PINNED_VIEWS

const rootRoute = createRootRoute({
  component: function EmbedLayout() {
    if (withShell())
      return (
        <KeelShell
          brand={
            <Group gap={6} wrap="nowrap">
              <IconSchool size={20} aria-hidden />
              <Text fw={700} fz="sm">
                Keel Demo
              </Text>
            </Group>
          }
        >
          <Outlet />
        </KeelShell>
      )
    return (
      <Box p="sm">
        <ViewAsBanner />
        <Outlet />
        <ScheduleDialogHost />
      </Box>
    )
  },
})

const indexRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/',
  component: () => (
    <Center mih={200} data-demo-page="index">
      <Text c="dimmed">Pick an entity from the navigation.</Text>
    </Center>
  ),
})

// Demo page of feature ui.themes (presets, color scheme and the tenant's branding).
const themesRoute = createRoute({ getParentRoute: () => rootRoute, path: '/themes', component: ThemesDemo })
// Demo page of feature ui.formats (formatting locales and a viewer zone that differs from the browser's).
const formatsRoute = createRoute({ getParentRoute: () => rootRoute, path: '/formats', component: FormatsDemo })
// Demo page of feature integration.mcp (the persona's MCP tools and a keel_query call).
const mcpRoute = createRoute({ getParentRoute: () => rootRoute, path: '/mcp', component: McpInspector })
// Demo page of feature integration.schedules (seeded schedule, run now, alarm subscription, Development mailbox).
const schedulesRoute = createRoute({ getParentRoute: () => rootRoute, path: '/schedules', component: SchedulesDemo })
// Demo page of feature model.semantics (JSON-LD object and @context, SHACL / SKOS / Turtle exports).
const semanticsRoute = createRoute({ getParentRoute: () => rootRoute, path: '/semantics', component: SemanticsDemo })

/**
 * One live demo inside an iframe: /embed/<persona>/<entity>[/<id>|/new][?view=..&shell=1&live=1]. Each frame has its own
 * KeelProvider, QueryClient and persona token, so two frames side by side compare roles (or the same persona twice).
 */
export function EmbedRoot({ persona }: { persona: string }) {
  const [router] = useState(() =>
    createRouter({
      routeTree: rootRoute.addChildren([indexRoute, themesRoute, formatsRoute, mcpRoute, schedulesRoute, semanticsRoute, ...createKeelRoutes(rootRoute)]),
      basepath: `/embed/${persona}`,
      defaultPreload: false,
    }),
  )
  const [registry] = useState(createAppRegistry)
  const [settings] = useState(settingsParam)
  useEffect(() => startReadySignal(), [])
  useEffect(() => registerDemoPaletteCommands(), [])
  return (
    <KeelProvider
      baseUrl={config.apiBaseUrl}
      getToken={() => personaToken(persona)}
      registry={registry}
      user={{ id: `demo:${persona}`, name: persona }}
      live={liveParam()}
      settings={settings}
    >
      <RouterProvider router={router} />
    </KeelProvider>
  )
}
