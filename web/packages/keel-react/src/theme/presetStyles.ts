import { useEffect, useLayoutEffect } from 'react'
import type { KeelThemeSpec } from './spec'

/** Attribute naming the active preset on `<html>` (and on a ThemePreview box): the scope root of the preset's stylesheet. */
export const THEME_ATTRIBUTE = 'data-keel-theme'

/**
 * A preset's stylesheet scoped to its subtrees: `@scope` from `[data-keel-theme='<id>']` down to (excluding) any nested element of another
 * preset, so a preview of preset A inside a page themed with B shows A only. The id is a validated preset id (`[a-z][a-z0-9-]*`).
 */
export const scopedPresetCss = (id: string, css: string): string =>
  `@scope ([${THEME_ATTRIBUTE}='${id}']) to ([${THEME_ATTRIBUTE}]:not([${THEME_ATTRIBUTE}='${id}'])) {\n${css}\n}\n`

const mounted = new Map<string, { element: HTMLStyleElement; users: number }>()

/**
 * Adds the preset's stylesheet to `document.head` (once per preset, reference counted) and returns the release function: the style
 * element is removed when the last user releases it, so switching presets leaves none of the previous preset's rules behind.
 */
export function acquirePresetStylesheet(spec: Pick<KeelThemeSpec, 'id' | 'stylesheet'>, doc: Document | undefined = globalThis.document): () => void {
  if (!spec.stylesheet || !doc) return () => {}
  const key = spec.id
  let entry = mounted.get(key)
  if (!entry) {
    const element = doc.createElement('style')
    element.setAttribute('data-keel-preset-styles', key)
    element.textContent = scopedPresetCss(key, spec.stylesheet)
    doc.head.appendChild(element)
    entry = { element, users: 0 }
    mounted.set(key, entry)
  }
  entry.users++
  let released = false
  return () => {
    if (released) return
    released = true
    const current = mounted.get(key)
    if (!current) return
    current.users--
    if (current.users <= 0) {
      current.element.remove()
      mounted.delete(key)
    }
  }
}

/** Ids of the presets whose stylesheet is currently in the document (for tests and diagnostics). */
export const mountedPresetStylesheets = (): string[] => [...mounted.keys()]

const useIsomorphicLayoutEffect = typeof document === 'undefined' ? useEffect : useLayoutEffect

/** Keeps a preset's stylesheet in the document while the calling component is mounted with that preset. */
export function usePresetStylesheet(spec: KeelThemeSpec | undefined): void {
  const id = spec?.id
  const css = spec?.stylesheet
  useIsomorphicLayoutEffect(() => (id && css ? acquirePresetStylesheet({ id, stylesheet: css }) : undefined), [id, css])
}

/** Marks `<html>` with the active preset id (removed on unmount) so the preset's scoped stylesheet applies to the whole page and portals. */
export function useRootPresetAttribute(id: string): void {
  useIsomorphicLayoutEffect(() => {
    const root = globalThis.document?.documentElement
    if (!root) return
    root.setAttribute(THEME_ATTRIBUTE, id)
    return () => root.removeAttribute(THEME_ATTRIBUTE)
  }, [id])
}
