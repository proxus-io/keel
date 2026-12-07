/**
 * Captions in view diff layers (Keel.Runtime LayerCaptions): a string (one text for every language) or per-locale texts
 * (`{ en: 'Pricing', tr: 'Fiyatlandırma' }`, at most 16 languages, 200 characters each). The server resolves them for `/api/meta`
 * (exact tag → language → `en` → first entry); these helpers serve editors that read and write raw layers.
 */
export type LayerCaption = string | Readonly<Record<string, string>>

export const MAX_CAPTION_LOCALES = 16

/** The text of `caption` for `locale`: exact tag (case-insensitive), then its language, then `en`, then the first entry. */
export const resolveLayerCaption = (caption: LayerCaption | null | undefined, locale: string): string | undefined => {
  if (caption == null || typeof caption === 'string') return caption ?? undefined
  const entries = Object.entries(caption)
  const find = (tag: string) => entries.find(([k]) => k.toLowerCase() === tag.toLowerCase())?.[1]
  return find(locale) ?? find(locale.split('-')[0] ?? locale) ?? find('en') ?? entries[0]?.[1]
}

/**
 * Sets the text of one language: a plain caption becomes `{ en: <old>, [locale]: text }` (the old text stays the fallback); an
 * empty `text` removes the language, and a single remaining entry stays an object so its language is kept.
 */
export const withLayerCaption = (caption: LayerCaption | null | undefined, locale: string, text: string): LayerCaption | null => {
  const map: Record<string, string> = typeof caption === 'string' ? (caption ? { en: caption } : {}) : { ...(caption ?? {}) }
  const key = Object.keys(map).find((k) => k.toLowerCase() === locale.toLowerCase()) ?? locale
  if (text) map[key] = text
  else delete map[key]
  if (Object.keys(map).length > MAX_CAPTION_LOCALES) throw new Error(`At most ${MAX_CAPTION_LOCALES} languages per caption.`)
  return Object.keys(map).length === 0 ? null : map
}
