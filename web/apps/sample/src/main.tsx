import '@mantine/core/styles.css'
import '@mantine/dates/styles.css'
import '@mantine/notifications/styles.css'
import '@mantine/charts/styles.css'
import '@mantine/spotlight/styles.css'
import '@keel/react/keel.css'
import { KeelThemeProvider } from '@keel/react'
import { localStorageColorSchemeManager } from '@mantine/core'
import { Notifications } from '@mantine/notifications'
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './i18n'
import { App } from './App'
import { CALLBACK_PATH, completeSignIn, SILENT_PATH, userManager } from './auth'
import { theme } from './theme'

const colorSchemeManager = localStorageColorSchemeManager({ key: 'keel-color-scheme' })

const render = (initialError?: string | null) =>
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      {/* Keel themes: the app theme refined by the user's preset (header menu) and, after sign-in, the tenant's branding. */}
      <KeelThemeProvider theme={theme} defaultColorScheme="auto" colorSchemeManager={colorSchemeManager}>
        <Notifications position="top-right" limit={4} />
        <App initialError={initialError} />
      </KeelThemeProvider>
    </StrictMode>,
  )

const start = async () => {
  const path = window.location.pathname
  if (path === SILENT_PATH) {
    // Hidden iframe of a silent renew: hand the response to the parent window and render nothing.
    await userManager.signinSilentCallback()
    return
  }
  if (path === CALLBACK_PATH) {
    try {
      const target = await completeSignIn()
      window.history.replaceState(null, '', target)
    } catch (error) {
      window.history.replaceState(null, '', '/')
      render(error instanceof Error ? `Sign-in failed: ${error.message}` : 'Sign-in failed.')
      return
    }
  }
  render()
}

void start()
