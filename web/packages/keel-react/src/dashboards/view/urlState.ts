// URL state of the viewer: ?from=&to=&zone=&refresh=&var-<name>=<value> (repeated for multi values)&kiosk. Read once on open,
// written with history.replaceState on change (no router dependency: the builder's routes own the path).

export interface ViewerUrlState {
  from?: string
  to?: string
  zone?: string
  refresh?: number
  variables: Record<string, string[]>
  kiosk: boolean
}

const TOKEN = /^[A-Za-z0-9:.+\-_/ ]{1,64}$/

/** Parses a search string (untrusted: bounded lengths and characters). */
export const parseViewerSearch = (search: string): ViewerUrlState => {
  const params = new URLSearchParams(search)
  const variables: Record<string, string[]> = {}
  for (const [key, value] of params) {
    if (!key.startsWith('var-')) continue
    const name = key.slice(4)
    if (!/^[A-Za-z][A-Za-z0-9_]{0,63}$/.test(name) || value.length > 256) continue
    ;(variables[name] ??= []).push(value)
  }
  const pick = (k: string) => {
    const v = params.get(k)
    return v && TOKEN.test(v) ? v : undefined
  }
  const refresh = Number(params.get('refresh'))
  return {
    from: pick('from'),
    to: pick('to'),
    zone: pick('zone'),
    refresh: Number.isFinite(refresh) && params.has('refresh') ? Math.max(0, Math.min(86400, Math.round(refresh))) : undefined,
    variables,
    kiosk: params.has('kiosk') && params.get('kiosk') !== '0' && params.get('kiosk') !== 'false',
  }
}

/** The search string of a state over `existing` params (other params are kept; viewer params replaced). */
export const viewerSearch = (state: ViewerUrlState, existing = ''): string => {
  const params = new URLSearchParams(existing)
  for (const key of [...params.keys()]) if (key.startsWith('var-') || ['from', 'to', 'zone', 'refresh', 'kiosk'].includes(key)) params.delete(key)
  if (state.from) params.set('from', state.from)
  if (state.to) params.set('to', state.to)
  if (state.zone) params.set('zone', state.zone)
  if (state.refresh !== undefined) params.set('refresh', String(state.refresh))
  for (const [name, values] of Object.entries(state.variables)) for (const v of values) params.append(`var-${name}`, v)
  if (state.kiosk) params.set('kiosk', '1')
  const s = params.toString()
  return s ? `?${s}` : ''
}

/** Replaces the current URL's search (keeps path and hash) without a navigation. */
export const replaceSearch = (search: string): void => {
  if (typeof window === 'undefined') return
  const { pathname, hash } = window.location
  if (window.location.search === search) return
  window.history.replaceState(window.history.state, '', `${pathname}${search}${hash}`)
}
