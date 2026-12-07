import '@mantine/core/styles.css'
import '@mantine/dates/styles.css'
import '@mantine/notifications/styles.css'
import '@mantine/charts/styles.css'
import '@mantine/code-highlight/styles.css'
import '@mantine/spotlight/styles.css'
import '@keel/react/keel.css'
import './center/center.css'
import { KeelThemeProvider } from '@keel/react'
import { localStorageColorSchemeManager } from '@mantine/core'
import { Notifications } from '@mantine/notifications'
import { lazy, StrictMode, Suspense } from 'react'
import { createRoot } from 'react-dom/client'
import { personaFromPath } from './auth/personas'
import { theme } from './theme'

// One SPA, two roots: /embed/<persona>/... is a live demo inside an iframe, everything else is the catalog UI.
const EmbedRoot = lazy(() => import('./embed/EmbedRoot').then((m) => ({ default: m.EmbedRoot })))
const CenterRoot = lazy(() => import('./center/CenterRoot').then((m) => ({ default: m.CenterRoot })))
// Dev-only component gallery (/gallery/...: Keel views over a fake API, every preset); not part of production builds.
const GalleryRoot = import.meta.env.DEV ? lazy(() => import('./gallery/GalleryRoot').then((m) => ({ default: m.GalleryRoot }))) : null
const gallery = GalleryRoot !== null && window.location.pathname.startsWith('/gallery')

const colorSchemeManager = localStorageColorSchemeManager({ key: 'keel-demo-color-scheme' })
const persona = personaFromPath(window.location.pathname)

// Fluent is the Demo Center's default look: live demos get Keel themes (presets + tenant branding, the preset choice shared by every
// frame, Fluent unless the user or the tenant picks another), and the catalog UI is rendered with the Fluent preset too.
createRoot(document.getElementById('root')!).render(
  <StrictMode>
    {gallery && GalleryRoot ? (
      <Suspense fallback={null}>
        <GalleryRoot />
      </Suspense>
    ) : persona ? (
      <KeelThemeProvider theme={theme} defaultPreset="fluent" defaultColorScheme="light" colorSchemeManager={colorSchemeManager} storageKey={`keel-demo.theme.${persona}`}>
        <Notifications position="top-right" limit={4} />
        <Suspense fallback={null}>
          <EmbedRoot persona={persona} />
        </Suspense>
      </KeelThemeProvider>
    ) : (
      <KeelThemeProvider theme={theme} defaultPreset="fluent" defaultColorScheme="light" colorSchemeManager={colorSchemeManager} storageKey="keel-demo.theme.catalog">
        <Notifications position="top-right" limit={4} />
        <Suspense fallback={null}>
          <CenterRoot />
        </Suspense>
      </KeelThemeProvider>
    )}
  </StrictMode>,
)
