import type { MetaCache } from './client'
import type { MetaDocument } from './types'

/** Session-storage meta cache, partitioned by a caller-supplied identity (e.g. the user's subject). */
export const sessionMetaCache = (identity: string): MetaCache => {
  const keyOf = (locale?: string) => (locale ? `keel.meta:${identity}:${locale}` : `keel.meta:${identity}`)
  return {
    load(locale) {
      try {
        const raw = globalThis.sessionStorage?.getItem(keyOf(locale))
        return raw ? (JSON.parse(raw) as { etag: string; meta: MetaDocument }) : null
      } catch {
        return null
      }
    },
    save(entry, locale) {
      try {
        globalThis.sessionStorage?.setItem(keyOf(locale), JSON.stringify(entry))
      } catch {
        // storage full or unavailable: the in-memory copy still works
      }
    },
  }
}
