import { mkdirSync, readdirSync, readFileSync, existsSync } from 'node:fs'
import { resolve } from 'node:path'
import { expect, type FrameLocator, type Page } from '@playwright/test'

const repo = resolve(import.meta.dirname, '../../../../..')
const featuresDir = resolve(repo, 'samples/DemoCenter.Module/Features')

export interface CatalogFeature {
  id: string
  status: 'ready' | 'preview' | 'planned'
  personas: string[]
  compare?: string[]
  demos: { label: string; kind: string; entity?: string }[]
}

/** Every feature.json, read from the repository (the same files the app bundles). */
export const catalog = (): CatalogFeature[] =>
  readdirSync(featuresDir).flatMap((area) =>
    readdirSync(resolve(featuresDir, area))
      .map((f) => resolve(featuresDir, area, f, 'feature.json'))
      .filter(existsSync)
      .map((p) => JSON.parse(readFileSync(p, 'utf8')) as CatalogFeature),
  )

/** Opens a feature page as `persona` (optionally a demo index) and waits for the live demo frame. */
export async function openFeature(page: Page, id: string, persona?: string, demoIndex?: number): Promise<FrameLocator> {
  const search = new URLSearchParams()
  if (persona) search.set('as', persona)
  if (demoIndex !== undefined) search.set('demo', String(demoIndex))
  await page.goto(`/f/${id}${search.size ? `?${search}` : ''}`)
  await expect(page.getByTestId('feature-page')).toHaveAttribute('data-feature', id)
  const frame = demo(page)
  await expect(frame.locator('body')).toHaveAttribute('data-demo-ready', '1')
  return frame
}

export const demo = (page: Page, testId = 'demo-frame'): FrameLocator => page.frameLocator(`[data-testid="${testId}"]`)

export const rows = (frame: FrameLocator) => frame.getByTestId('keel-row')
export const rowCount = (frame: FrameLocator) => frame.getByTestId('keel-row-count')

/** Saves a screenshot to KEEL_SCREENS_DIR (default artifacts/demo-center/screens). */
export async function shot(page: Page, name: string, fullPage = false) {
  const dir = process.env.KEEL_SCREENS_DIR ?? resolve(repo, 'artifacts/demo-center/screens')
  mkdirSync(dir, { recursive: true })
  await page.screenshot({ path: resolve(dir, name), fullPage })
}
