import type { Feature } from './types'

/** Lower-cased haystack of a feature: id, title, summary, tags, covers, entity ids. */
export const haystack = (f: Feature): string =>
  [f.id, f.title, f.summary, ...(f.tags ?? []), ...(f.covers ?? []), ...(f.model?.entities ?? []), ...(f.model?.roles ?? [])]
    .join(' ')
    .toLowerCase()

/** Features matching every whitespace-separated term of the query (empty query: all). */
export const searchFeatures = (features: Feature[], query: string): Feature[] => {
  const terms = query.toLowerCase().split(/\s+/).filter(Boolean)
  if (terms.length === 0) return features
  return features.filter((f) => {
    const text = haystack(f)
    return terms.every((t) => text.includes(t))
  })
}
