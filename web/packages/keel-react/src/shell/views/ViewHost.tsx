import { useSearch } from '@tanstack/react-router'
import { createContext, use, type ReactNode } from 'react'

/** What a form reports to the view host: unsaved changes, its title, and how to save it (used when its tab is closed). */
export interface ViewGuard {
  dirty: boolean
  title?: string
  canSave: boolean
  save: () => Promise<boolean>
}

/** A location a navigation leads to, as the router's blocker sees it. */
export interface NextLocation {
  routeId: string
  pathname: string
  params: Record<string, unknown>
  search: Record<string, unknown>
}

/**
 * The host a view is rendered in by the shell (a tab, or the list / detail pair of the drawer and split modes). Views rendered by plain
 * routes have none and behave as before.
 */
export interface ViewHostValue {
  /** The search parameters of this view's own location (an inactive tab must not see the active tab's). */
  search: Record<string, unknown>
  /** Would navigating to `next` replace this view (so unsaved changes must be confirmed)? */
  blocks: (next: NextLocation) => boolean
  /** The form's state for the tab strip (dirty dot, caption) and for closing the tab; null when the form unmounts. */
  report: (guard: ViewGuard | null) => void
}

const ViewHostContext = createContext<ViewHostValue | null>(null)

export function ViewHostProvider({ value, children }: { value: ViewHostValue; children: ReactNode }) {
  return <ViewHostContext value={value}>{children}</ViewHostContext>
}

/** The view host, or null for views rendered by plain routes. */
export const useViewHost = (): ViewHostValue | null => use(ViewHostContext)

/** The search parameters of the view's own location: the host's (tabs keep their own), else the router's. */
export const useViewSearch = (): Record<string, unknown> => {
  const routed = useSearch({ strict: false }) as Record<string, unknown>
  return useViewHost()?.search ?? routed
}
