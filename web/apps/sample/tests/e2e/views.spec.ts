import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
import { expect, test, type Page } from '@playwright/test'
import { apiCall, login, rows, seriousViolations } from './helpers'

/** Screenshots of the view features (KEEL_VIEWS_SHOTS, default test-results/views). */
const dir = process.env.KEEL_VIEWS_SHOTS ?? resolve(import.meta.dirname, '../../test-results/views')
const snap = async (page: Page, name: string) => {
  mkdirSync(dir, { recursive: true })
  await page.screenshot({ path: resolve(dir, name) })
}

const stamp = () => `${Date.now() % 1_000_000}`

async function product(page: Page, body: Record<string, unknown>): Promise<string> {
  const r = await apiCall(page, 'POST', '/data/Inventory.Product', { Price: 100, Cost: 40, ...body })
  expect(r.status).toBe(201)
  return (r.json as { Id: string }).Id
}

async function searchProducts(page: Page, text: string) {
  await page.goto('/Inventory.Product')
  await page.getByRole('textbox', { name: 'Search Product' }).fill(text)
  await expect(rows(page)).toHaveCount(1)
}

test.describe('views: layout, appearance, variants', () => {
  test('admin: tabbed and grouped Product detail from ProductViews (axe clean)', async ({ page }) => {
    await login(page, 'admin')
    const name = `E2E layout ${stamp()}`
    const id = await product(page, { Name: name, Sku: `LAY-${stamp()}`, Stock: 50 })
    try {
      await page.goto(`/Inventory.Product/${id}`)
      await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
      const identity = page.getByTestId('keel-group-Identity')
      await expect(identity).toBeVisible()
      await expect(identity.getByLabel('Sku')).toBeVisible()
      for (const tab of ['Pricing', 'Stock', 'Tags']) await expect(page.getByTestId(`keel-tab-${tab}`)).toBeVisible()
      await expect(page.getByRole('tab', { name: 'Tags (0)' })).toBeVisible() // a tab holding one collection shows its count
      await expect(page.locator('[data-member="Cost"]')).toBeVisible()
      await expect(page.locator('[data-member="Margin"]')).toBeVisible()
      expect(await seriousViolations(page), 'tabbed detail view').toEqual([])
      await snap(page, 'detail-tabs-admin.png')
      await page.getByRole('tab', { name: 'Stock', exact: true }).click()
      await expect(page.getByTestId('keel-collection-Movements')).toBeVisible()
      expect(await seriousViolations(page), 'tabbed detail view, Stock tab').toEqual([])
    } finally {
      await apiCall(page, 'DELETE', `/data/Inventory.Product/${id}`)
    }
  })

  test('sam (SalesRep): no Cost / Margin, no empty group or tab', async ({ page }) => {
    await login(page, 'sam')
    await page.goto('/Inventory.Product')
    await rows(page).first().click()
    await expect(page.getByTestId('keel-group-Identity')).toBeVisible()
    await expect(page.locator('[data-member="Cost"]')).toHaveCount(0)
    await expect(page.locator('[data-member="Margin"]')).toHaveCount(0)
    await expect(page.locator('[data-member="Price"]')).toBeVisible()
    // Every rendered group has at least one field.
    for (const group of await page.locator('[data-testid^="keel-group-"]').all()) await expect(group.locator('.keel-layout-item').first()).toBeVisible()
    await snap(page, 'detail-tabs-sam.png')
  })

  test('appearance: discontinued rows struck through, Price locked in the form (UI only), low stock cell highlighted', async ({ page }) => {
    await login(page, 'admin')
    const s = stamp()
    const old = await product(page, { Name: `E2E discontinued ${s}`, Sku: `DIS-${s}`, Stock: 50, Status: 'Discontinued' })
    const low = await product(page, { Name: `E2E lowstock ${s}`, Sku: `LOW-${s}`, Stock: 3, Status: 'Active' })
    try {
      await searchProducts(page, `E2E discontinued ${s}`)
      const row = rows(page).first()
      await expect(row).toHaveAttribute('data-appearance', 'styled')
      await expect(row).toHaveCSS('text-decoration-line', 'line-through')
      await snap(page, 'list-discontinued.png')

      await row.click()
      const price = page.locator('[data-member="Price"]')
      await expect(price).toHaveAttribute('data-disabled', 'true')
      await expect(page.locator('[data-member="Name"]')).not.toHaveAttribute('data-disabled', 'true')

      await searchProducts(page, `E2E lowstock ${s}`)
      const cell = rows(page).first().locator('td[data-column="Stock"]')
      await expect(cell).toHaveAttribute('data-appearance', 'styled')
      await expect(cell).toHaveCSS('font-weight', '700')
      await expect(rows(page).first()).not.toHaveAttribute('data-appearance', 'styled')
      await snap(page, 'list-low-stock.png')
    } finally {
      await apiCall(page, 'DELETE', `/data/Inventory.Product/${old}`)
      await apiCall(page, 'DELETE', `/data/Inventory.Product/${low}`)
    }
  })

  test('variants: alice saves "My products", it survives a reload, then deletes it', async ({ page }) => {
    await login(page, 'alice')
    await page.goto('/Inventory.Product')
    await expect(rows(page).first()).toBeVisible()
    const name = `My products ${stamp()}`
    // Leftovers of an aborted run.
    const listed = await apiCall(page, 'GET', '/views/Inventory.Product.ListView/variants')
    for (const v of listed.json as { id: string; name: string }[])
      if (v.name.startsWith('My products')) await apiCall(page, 'DELETE', `/views/Inventory.Product.ListView/variants/${v.id}`)
    const menu = page.getByTestId('keel-variant-menu')
    await expect(menu).toHaveText(/View: Default/)
    await page.getByRole('combobox', { name: 'Group by' }).click()
    await page.getByRole('option', { name: 'Status' }).click()
    await expect(page.getByTestId('keel-group-row').first()).toBeVisible()

    await menu.click()
    await page.getByRole('menuitem', { name: 'Save as…' }).click()
    const dialog = page.getByRole('dialog', { name: 'Save view as' })
    await dialog.getByLabel('Name').fill(name)
    const saved = page.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/views\/Inventory\.Product\.ListView\/variants$/.test(r.url()))
    await dialog.getByRole('button', { name: 'Save' }).click()
    expect((await saved).status()).toBe(201)
    await expect(menu).toHaveText(new RegExp(`View: ${name}`))

    await page.reload()
    await expect(rows(page).first()).toBeVisible()
    await expect(page.getByTestId('keel-group-row')).toHaveCount(0) // not the default variant: the view's default state
    expect(await seriousViolations(page), 'list with the variant menu').toEqual([])
    await menu.click()
    await expect(page.getByTestId('keel-variant-item').filter({ hasText: name })).toBeVisible()
    await page.waitForTimeout(300) // let the dropdown transition finish before the screenshot
    await snap(page, 'variant-menu.png')
    await page.getByTestId('keel-variant-item').filter({ hasText: name }).click()
    await expect(page.getByTestId('keel-group-row').first()).toBeVisible()
    await expect(page.getByRole('combobox', { name: 'Group by' })).toHaveValue('Status')

    await menu.click()
    const deleted = page.waitForResponse((r) => r.request().method() === 'DELETE' && /\/variants\/[0-9a-f-]{36}$/.test(r.url()))
    await page.getByRole('menuitem', { name: `Delete “${name}”` }).click()
    expect((await deleted).status()).toBe(204)
    await expect(menu).toHaveText(/View: Default/)
  })

  test('named view: ?view=Quick shows the three Quick edit fields', async ({ page }) => {
    await login(page, 'admin')
    const name = `E2E quick ${stamp()}`
    const id = await product(page, { Name: name, Sku: `QV-${stamp()}`, Stock: 50 })
    try {
      await page.goto(`/Inventory.Product/${id}?view=Quick`)
      await expect(page.getByTestId('keel-view-caption')).toHaveText('Quick edit')
      await expect(page.locator('.keel-layout-item')).toHaveCount(3)
      for (const m of ['Name', 'Price', 'Status']) await expect(page.locator(`[data-member="${m}"]`)).toBeVisible()
      await expect(page.getByTestId('keel-group-Identity')).toHaveCount(0)
      await snap(page, 'quick-view.png')
    } finally {
      await apiCall(page, 'DELETE', `/data/Inventory.Product/${id}`)
    }
  })
})
