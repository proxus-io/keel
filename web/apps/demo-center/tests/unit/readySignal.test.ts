import { describe, expect, it } from 'vitest'
import { viewRendered } from '../../src/embed/readySignal'

/** A document stub: elements are matched by their data-testid (or class / role) against each part of a selector list. */
function doc(present: string[]): Document {
  const has = (selector: string) =>
    selector.split(',').map((s) => s.trim()).some((s) => present.some((p) => s === p || s.startsWith(p + ' ') || s === `[data-testid="${p}"]`))
  return {
    querySelectorAll: (selector: string) => (has(selector) ? [{ offsetParent: {}, getClientRects: () => [1] }] : []),
    querySelector: (selector: string) => (has(selector) ? {} : null),
  } as unknown as Document
}

describe('viewRendered', () => {
  it('reports pages without a grid or form once they render', () => {
    for (const page of ['keel-calendars', 'keel-dashboard', 'keel-settings-page']) expect(viewRendered(doc([page]))).toBe(true)
  })

  it('waits while a loader is visible or nothing rendered yet', () => {
    expect(viewRendered(doc([]))).toBe(false)
    expect(viewRendered(doc(['.mantine-Loader-root', 'keel-calendars']))).toBe(false)
  })
})
