import type { MetaDocument, ViewAsSession } from './types'

// The read-only "view as" session of this browser tab (sessionStorage `keel.viewAs:{user}`): the token is sent as X-Keel-View-As by the
// provider's client until it expires or the user exits. The server verifies it on every request (HMAC, tenant, admin, expiry) and
// allows read operations only; the UI hides writes as a convenience.

const STORAGE_KEY = 'keel.viewAs'
let scope = ''
const listeners = new Set<() => void>()
let cached: { raw: string | null; session: ViewAsSession | null } | undefined

const isSession = (value: unknown): value is ViewAsSession => {
  const v = value as Partial<ViewAsSession> | null
  return (
    !!v &&
    typeof v.token === 'string' &&
    typeof v.expiresAt === 'string' &&
    Array.isArray(v.roles) &&
    v.roles.every((r) => typeof r === 'string') &&
    (v.userId == null || typeof v.userId === 'string')
  )
}

const storageKey = () => (scope ? `${STORAGE_KEY}:${scope}` : STORAGE_KEY)

/**
 * Binds the session to the signed-in identity (KeelProvider sets the user id): same-origin frames share sessionStorage, and a token
 * minted for one administrator must never be sent with another identity's requests.
 */
export const setViewAsScope = (identity: string): void => {
  if (identity === scope) return
  scope = identity
  cached = undefined
}

const read = (): ViewAsSession | null => {
  let raw: string | null = null
  try {
    raw = globalThis.sessionStorage?.getItem(storageKey()) ?? null
  } catch {
    raw = null
  }
  if (cached && cached.raw === raw) return cached.session
  let session: ViewAsSession | null = null
  try {
    const parsed: unknown = raw ? JSON.parse(raw) : null
    session = isSession(parsed) ? parsed : null
  } catch {
    session = null
  }
  cached = { raw, session }
  return session
}

const expired = (session: ViewAsSession, now = Date.now()): boolean => !(Date.parse(session.expiresAt) > now)

/** The current view-as session (null when none or expired). Stable identity between changes (useSyncExternalStore). */
export const viewAsSession = (): ViewAsSession | null => {
  const session = read()
  return session && !expired(session) ? session : null
}

/** The token to send as X-Keel-View-As, if a session is active. */
export const viewAsToken = (): string | undefined => viewAsSession()?.token

/** Starts (session) or ends (null) view-as for this tab and notifies subscribers. Callers clear cached server data. */
export const setViewAsSession = (session: ViewAsSession | null): void => {
  try {
    if (session) globalThis.sessionStorage?.setItem(storageKey(), JSON.stringify(session))
    else globalThis.sessionStorage?.removeItem(storageKey())
  } catch {
    // storage unavailable: view-as cannot persist; the server still rejects writes for a sent token
  }
  cached = undefined
  for (const listener of listeners) listener()
}

export const subscribeViewAs = (listener: () => void): (() => void) => {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

/** The meta-cache identity of a user under view-as: `{sub}|viewAs:{roles}` (each viewed role set has its own documents and ETags). */
export const viewAsIdentity = (subject: string, session: Pick<ViewAsSession, 'roles'> | null): string =>
  session ? `${subject}|viewAs:${[...session.roles].sort().join(',')}` : subject

/** The meta as a read-only UI sees it: no create, write or delete, no writable members, no actions (the server enforces anyway). */
export const readOnlyMeta = (meta: MetaDocument): MetaDocument => ({
  ...meta,
  entities: meta.entities.map((entity) => ({
    ...entity,
    operations: { ...entity.operations, write: false, create: false, delete: false, export: false, import: false, bulkEdit: false, bulkDelete: false },
    members: entity.members.map((member) => ({ ...member, canWrite: false, canCreate: false })),
    actions: [],
  })),
})
