// Drill-down links and navigation of widgets: templated targets (${__value}, ${__id}, ${__entity}, ${__time}, ${var}), target
// kinds (app route, runtime / code dashboard, https URL) and router-optional navigation.

import { useRouter } from '@tanstack/react-router'
import type { DashboardLink } from '../model/doc'
import { paths } from '../../shell/paths'
import { dashPaths } from '../builder/dashPaths'

/** Route of a runtime dashboard; hosts that mount the viewer elsewhere replace it with setRuntimeDashboardPath. */
let runtimePath = (id: string): string => dashPaths.view(id)

export const setRuntimeDashboardPath = (fn: (id: string) => string): void => {
  runtimePath = fn
}

export const runtimeDashboardPath = (id: string): string => runtimePath(id)

/** Replaces `${name}` placeholders: built-ins (`__value`, `__id`, `__entity`, `__time`) and variables (multi values comma-joined). */
export const interpolate = (text: string, values: Record<string, string | readonly string[] | undefined>, encode = false): string =>
  text.replace(/\$\{([A-Za-z_][A-Za-z0-9_]*)\}/g, (match, name: string) => {
    const v = values[name]
    if (v === undefined) return match
    const s = typeof v === 'string' ? v : v.join(',')
    return encode ? encodeURIComponent(s) : s
  })

export type LinkTarget = { kind: 'external'; href: string } | { kind: 'route'; to: string }

/**
 * Where a link goes: https URLs open in a new tab (other schemes are refused), "/..." is an app route, "Module.Name" a code dashboard,
 * anything else a runtime dashboard id. `search` (time, variables) is appended to dashboards when the link keeps them.
 */
export const linkTarget = (target: string, search?: string): LinkTarget | null => {
  const t = target.trim()
  if (/^https:\/\//i.test(t)) return { kind: 'external', href: t }
  if (/^[a-z][a-z0-9+.-]*:/i.test(t) || t.startsWith('//')) return null
  if (t.startsWith('/')) return { kind: 'route', to: t }
  if (!/^[A-Za-z0-9_.-]{1,128}$/.test(t)) return null
  const base = t.includes('.') ? paths.dashboard(t) : runtimeDashboardPath(t)
  return { kind: 'route', to: search ? `${base}${base.includes('?') ? '&' : '?'}${search}` : base }
}

/** The search string a dashboard link carries (`keepTime` / `keepVariables`). */
export const linkSearch = (link: Pick<DashboardLink, 'keepTime' | 'keepVariables'>, time: { from: string; to?: string }, variables: Record<string, string[]>): string => {
  const params = new URLSearchParams()
  if (link.keepTime) {
    params.set('from', time.from)
    if (time.to) params.set('to', time.to)
  }
  if (link.keepVariables) for (const [k, v] of Object.entries(variables)) for (const x of v) params.append(`var-${k}`, x)
  return params.toString()
}

/** Navigates within the app (router when present, else a full load); external targets open a new tab. */
export const useDashNavigate = (): ((target: LinkTarget) => void) => {
  const router = useRouter({ warn: false }) as ReturnType<typeof useRouter> | undefined
  return (target) => {
    if (target.kind === 'external') {
      window.open(target.href, '_blank', 'noopener,noreferrer')
      return
    }
    if (router) void router.navigate({ href: target.to })
    else window.location.assign(target.to)
  }
}
