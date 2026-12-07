import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
import AxeBuilder from '@axe-core/playwright'
import { expect, type Page } from '@playwright/test'

export type DemoUser = 'admin' | 'alice' | 'sam' | 'victor' | 'tina'
export const PASSWORD = 'keel'

/** Signs in through the real Keycloak login page (PKCE) and waits for the shell. */
export async function login(page: Page, user: DemoUser, path = '/') {
  await page.goto(path)
  await page.getByRole('button', { name: 'Sign in with Keycloak' }).click()
  await page.waitForURL(/localhost:58080\/realms\/keel\//)
  await page.locator('#username').fill(user)
  await page.locator('#password').fill(PASSWORD)
  await page.locator('#kc-login').click()
  await page.waitForURL((url) => url.host === 'localhost:5173' && !url.pathname.startsWith('/auth/'))
  await expect(page.getByTestId('user-menu')).toBeVisible()
}

export const grid = (page: Page) => page.getByTestId('keel-grid')
export const rows = (page: Page) => page.getByTestId('keel-row')
export const rowCount = (page: Page) => page.getByTestId('keel-row-count')
export const columnHeader = (page: Page, caption: string) =>
  grid(page).locator('thead th').filter({ has: page.locator('.keel-header-text', { hasText: new RegExp(`^${caption}$`) }) })

export async function openEntity(page: Page, caption: string) {
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: caption, exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: caption })).toBeVisible()
}

/** Axe scan (WCAG 2.x A/AA); returns serious/critical violations only. */
export async function seriousViolations(page: Page) {
  const results = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
  return results.violations
    .filter((v) => v.impact === 'serious' || v.impact === 'critical')
    .map((v) => ({ id: v.id, impact: v.impact, help: v.help, count: v.nodes.length, nodes: v.nodes.slice(0, 5).map((n) => `${n.target.join(' ')} :: ${n.failureSummary?.split('\n')[1] ?? ''}`) }))
}

/** Numeric value of a rendered cell ("1,234.50" → 1234.5). */
export const cellNumber = (text: string) => Number(text.replace(/[^0-9.-]/g, ''))

export const API = 'http://localhost:5080/api'

/** Calls the API with the signed-in user's token (oidc-client-ts keeps it in sessionStorage). */
export async function apiCall(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: unknown }> {
  return page.evaluate(
    async ({ url, method, body }) => {
      const key = Object.keys(sessionStorage).find((k) => k.startsWith('oidc.user:'))!
      const token = (JSON.parse(sessionStorage.getItem(key)!) as { access_token: string }).access_token
      const response = await fetch(url, {
        method,
        headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
      })
      const text = await response.text()
      return { status: response.status, json: text ? (JSON.parse(text) as unknown) : null }
    },
    { url: API + path, method, body },
  )
}

/** Creates a draft product through the API (seeded data and row counts of other specs stay untouched); returns its id. */
export async function createProduct(page: Page, name: string, sku: string): Promise<string> {
  const r = await apiCall(page, 'POST', '/data/Inventory.Product', { Name: name, Sku: sku, Price: 100, Cost: 40 })
  expect(r.status).toBe(201)
  return (r.json as { Id: string }).Id
}

/** Saves a screenshot when KEEL_SCREENS_DIR is set (no-op otherwise). */
export async function shot(page: Page, name: string) {
  const dir = process.env.KEEL_SCREENS_DIR
  if (!dir) return
  mkdirSync(dir, { recursive: true })
  await page.screenshot({ path: resolve(dir, name) })
}
