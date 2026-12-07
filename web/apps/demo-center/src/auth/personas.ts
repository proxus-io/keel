import { config } from '../config'

/** A persona as served by GET /api/demo/personas (DemoCenter.Host, Development only). */
export interface PersonaInfo {
  id: string
  name: string
  description: string
  userId: string
  tenantId: string
  tenant: string
  roles: string[]
  locale?: string
  /** IANA zone of the token's zoneinfo claim. */
  zone?: string
}

interface CachedToken {
  token: string
  expiresAt: number
}

const REFRESH_MARGIN_MS = 60_000
const key = (persona: string) => `keel.demo.token.${persona}`
const pending = new Map<string, Promise<string>>()

const readCache = (persona: string): CachedToken | null => {
  try {
    const raw = sessionStorage.getItem(key(persona))
    return raw ? (JSON.parse(raw) as CachedToken) : null
  } catch {
    return null
  }
}

/** A dev token of `persona` (cached per tab in sessionStorage, refreshed 60 s before it expires). */
export const personaToken = (persona: string): Promise<string> => {
  const cached = readCache(persona)
  if (cached && cached.expiresAt - REFRESH_MARGIN_MS > Date.now()) return Promise.resolve(cached.token)
  const inflight = pending.get(persona)
  if (inflight) return inflight
  const request = fetch(`${config.apiBaseUrl}/demo/token/${encodeURIComponent(persona)}`, { method: 'POST' })
    .then(async (r) => {
      if (!r.ok) throw new Error(`Token for persona '${persona}' failed: HTTP ${r.status}`)
      const body = (await r.json()) as { token: string; expiresAt: string }
      const entry: CachedToken = { token: body.token, expiresAt: Date.parse(body.expiresAt) }
      try {
        sessionStorage.setItem(key(persona), JSON.stringify(entry))
      } catch {
        // storage unavailable: no cache
      }
      return entry.token
    })
    .finally(() => pending.delete(persona))
  pending.set(persona, request)
  return request
}

export const fetchPersonas = async (): Promise<PersonaInfo[]> => {
  const r = await fetch(`${config.apiBaseUrl}/demo/personas`)
  if (!r.ok) throw new Error(`HTTP ${r.status}`)
  return (await r.json()) as PersonaInfo[]
}

/** Persona id from an embed path: /embed/<persona>/... */
export const personaFromPath = (pathname: string): string | null => {
  const m = /^\/embed\/([a-z]+)(?:\/|$)/.exec(pathname)
  return m ? m[1]! : null
}
