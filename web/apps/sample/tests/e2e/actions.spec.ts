import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
import { expect, test, type Page } from '@playwright/test'
import { login, openEntity, rowCount, rows } from './helpers'

const API = 'http://localhost:5080/api'
const shots = process.env.KEEL_ACTION_SHOTS
if (shots) mkdirSync(shots, { recursive: true })
const shot = async (page: Page, name: string) => {
  if (shots) await page.screenshot({ path: resolve(shots, name) })
}

/** Calls the API with the signed-in user's token (oidc-client-ts keeps it in sessionStorage). */
async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: unknown }> {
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

/** Creates draft products for a test (through the API, so seeded data and row counts of other specs stay untouched). */
async function createProducts(page: Page, prefix: string, count: number, price = 100, cost = 40): Promise<string[]> {
  const ids: string[] = []
  for (let i = 1; i <= count; i++) {
    const r = await api(page, 'POST', '/data/Inventory.Product', { Name: `${prefix} ${i}`, Sku: `${prefix}-${i}`, Price: price, Cost: cost })
    expect(r.status).toBe(201)
    ids.push((r.json as { Id: string }).Id)
  }
  return ids
}

async function deleteProducts(page: Page, ids: string[]) {
  for (const id of ids) await api(page, 'DELETE', `/data/Inventory.Product/${id}`)
}

async function search(page: Page, text: string, expected: string) {
  await page.getByRole('textbox', { name: 'Search Product' }).fill(text)
  await expect(rowCount(page)).toHaveText(expected)
}

test.describe('server actions and validation', () => {
  test('grid multi-select (click, Shift+click, select all) runs Activate on the selection', async ({ page }) => {
    const prefix = `E2E-ACT-${Date.now()}`
    await login(page, 'admin')
    await openEntity(page, 'Product')
    const ids = await createProducts(page, prefix, 3)
    try {
      await search(page, prefix, '3 rows')
      const toolbar = page.getByTestId('keel-server-actions')
      await expect(toolbar.getByTestId('keel-action-Activate')).toBeDisabled()

      // Click row 1, Shift+click row 3 ⇒ 3 selected; then untick row 2.
      const boxes = page.getByTestId('keel-row-select')
      await boxes.nth(0).click()
      await boxes.nth(2).click({ modifiers: ['Shift'] })
      await expect(page.getByTestId('keel-selection-count')).toHaveText('3 selected')
      await boxes.nth(1).click()
      await expect(page.getByTestId('keel-selection-count')).toHaveText('2 selected')
      // Header checkbox: all loaded rows.
      await page.getByTestId('keel-select-all').click()
      await expect(page.getByTestId('keel-selection-count')).toHaveText('3 selected')
      for (let i = 0; i < 3; i++) await expect(boxes.nth(i)).toBeChecked()
      await shot(page, '1-grid-selection.png')

      const ran = page.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/api/actions/Inventory.Product.Activate'))
      await toolbar.getByTestId('keel-action-Activate').click()
      expect(((await ran).postDataJSON() as { ids: string[] }).ids.sort()).toEqual([...ids].sort())
      await expect(page.getByText('3 products activated.')).toBeVisible()
      await expect(page.getByTestId('keel-selection-count')).toHaveCount(0)
      await expect(rows(page).filter({ hasText: 'Active' })).toHaveCount(3)
      await shot(page, '2-activate-result.png')

      // Running it again fails the TargetCriteria (Status = Draft) on every target: the server answers 400 invalidIds.
      await page.getByTestId('keel-select-all').click()
      await toolbar.getByTestId('keel-action-Activate').click()
      await expect(page.getByText(/3 selected objects not applicable/)).toBeVisible()
    } finally {
      await deleteProducts(page, ids)
    }
  })

  test('popup action with parameters: field errors from the server, then success', async ({ page }) => {
    const prefix = `E2E-POP-${Date.now()}`
    await login(page, 'admin')
    await openEntity(page, 'Product')
    const ids = await createProducts(page, prefix, 2, 100, 40)
    try {
      await search(page, prefix, '2 rows')
      await page.getByTestId('keel-select-all').click()
      await page.getByTestId('keel-action-menu-Pricing').click()
      await page.getByRole('menuitem', { name: 'Adjust price…' }).click()
      const popup = page.getByRole('dialog', { name: 'Adjust price' })
      await expect(popup).toBeVisible()
      await expect(popup.getByLabel('Change (%)')).toHaveValue('10') // initializer default from meta

      // A server-side rule ([Range] is enforced by the editor): -70 % puts the prices below the cost ⇒ 400, shown in the popup.
      await popup.getByLabel('Change (%)').fill('-70')
      await popup.getByTestId('keel-action-run').click()
      await expect(popup.getByRole('alert')).toContainText('must not be below the cost')
      await shot(page, '3-popup-server-error.png')

      await popup.getByLabel('Change (%)').fill('25')
      await popup.getByLabel('Reason').fill('E2E')
      const ran = page.waitForRequest((r) => r.url().endsWith('/api/actions/Inventory.Product.AdjustPrice'))
      await popup.getByTestId('keel-action-run').click()
      expect(((await ran).postDataJSON() as { parameters: unknown }).parameters).toEqual({ Percent: 25, Reason: 'E2E' })
      await expect(page.getByText('Prices of 2 product(s) changed by 25 %.')).toBeVisible()
      await expect(popup).toHaveCount(0)
      await expect(rows(page).filter({ hasText: '125.00' })).toHaveCount(2)
      await shot(page, '4-popup-success.png')

      // Detail view: single-choice action with a confirmation-free menu, and $actions-based enablement.
      await rows(page).first().click()
      await page.getByTestId('keel-action-SetStatus').click()
      await page.getByTestId('keel-choice-SetStatus-Active').click()
      await expect(page.getByText(/Status set to Active on 1 product/)).toBeVisible()
      await expect(page.getByTestId('keel-action-Activate')).toBeDisabled() // TargetCriteria: drafts only
      await page.getByTestId('keel-action-Discontinue').click()
      const confirm = page.getByRole('dialog', { name: 'Discontinue' })
      await expect(confirm).toContainText('It can no longer be sold.')
      await shot(page, '5-confirmation.png')
      await confirm.getByTestId('keel-action-confirm').click()
      await expect(page.getByText(/discontinued\./)).toBeVisible()
      await expect(page.getByTestId('keel-action-Discontinue')).toBeDisabled()
    } finally {
      await deleteProducts(page, ids)
    }
  })

  test('validation errors from entity logic and [Unique] are shown on their fields', async ({ page }) => {
    const prefix = `E2E-VAL-${Date.now()}`
    await login(page, 'admin')
    await openEntity(page, 'Product')
    const [existing] = await createProducts(page, prefix, 1)
    let created: string | undefined
    try {
      await page.getByRole('button', { name: 'New' }).click()
      await expect(page.getByRole('heading', { level: 1, name: 'New Product' })).toBeVisible()
      await expect(page.getByRole('combobox', { name: 'Status' })).toHaveValue('Draft') // GET /new (EntityLogic.OnCreated)

      await page.getByLabel('Name').fill(`${prefix} new`)
      await page.getByLabel('Sku').fill(`${prefix}-1`) // taken
      await page.getByLabel('Price').fill('10')
      await page.getByLabel('Cost').fill('20') // below cost
      await page.getByRole('button', { name: 'Create' }).click()
      await expect(page.getByText('The price must not be below the cost (unless the product is discontinued).')).toBeVisible()
      await expect(page.getByText('Another product already uses this SKU.')).toBeVisible()
      await expect(page.getByLabel('Price')).toHaveAttribute('aria-invalid', 'true')
      await shot(page, '6-validation-errors.png')

      await page.getByLabel('Sku').fill(`${prefix}-2`)
      await page.getByLabel('Price').fill('30')
      const response = page.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/data\/Inventory\.Product$/.test(r.url()))
      await page.getByRole('button', { name: 'Create' }).click()
      expect((await response).status()).toBe(201)
      created = ((await (await response).json()) as { Id: string }).Id
      const margin = page.getByRole('textbox', { name: 'Margin' })
      await expect(margin).toHaveValue('10') // calculated member, read-only
      await expect(margin).toHaveAttribute('readonly', '')
      await shot(page, '7-detail-calculated.png')
    } finally {
      await deleteProducts(page, [existing!, ...(created ? [created] : [])])
    }
  })

  test('alice (Sales) does not see the denied Adjust price action', async ({ page }) => {
    await login(page, 'alice')
    await openEntity(page, 'Product')
    await expect(page.getByTestId('keel-action-Activate')).toBeVisible()
    await expect(page.getByTestId('keel-action-menu-Pricing')).toHaveCount(0)
    await expect(page.getByTestId('keel-action-AdjustPrice')).toHaveCount(0)
  })
})
