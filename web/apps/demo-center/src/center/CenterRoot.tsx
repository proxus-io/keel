import { CodeHighlightAdapterProvider } from '@mantine/code-highlight'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { RouterProvider } from '@tanstack/react-router'
import { useState } from 'react'
import { shikiAdapter } from '../code/highlighter'
import { CenterI18nProvider } from './i18n'
import { createCenterRouter } from './router'

/** The catalog UI: feature tree, search, feature pages with live demo frames and code. */
export function CenterRoot() {
  const [router] = useState(createCenterRouter)
  const [queryClient] = useState(() => new QueryClient({ defaultOptions: { queries: { retry: 1, refetchOnWindowFocus: false } } }))
  return (
    <QueryClientProvider client={queryClient}>
      <CenterI18nProvider>
        <CodeHighlightAdapterProvider adapter={shikiAdapter}>
          <RouterProvider router={router} />
        </CodeHighlightAdapterProvider>
      </CenterI18nProvider>
    </QueryClientProvider>
  )
}
