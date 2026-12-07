import { expect, test, type Page } from '@playwright/test'
import { apiCall, createProduct, login, seriousViolations, shot } from './helpers'

const SAM = 'a0000000-0000-4000-8000-000000000006'

async function openHistory(page: Page, id: string, name: string) {
  await page.goto(`/Inventory.Product/${id}`)
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
  await page.getByTestId('keel-tab-History').click()
  await expect(page.getByTestId('keel-history')).toBeVisible()
}

test('History tab: admin sees every change with sensitive values hidden; SalesRep sees only readable members', async ({ browser }) => {
  const admin = await (await browser.newContext()).newPage()
  await login(admin, 'admin')
  const name = `E2E history ${Date.now()}`
  const id = await createProduct(admin, name, `HI-${Date.now() % 1_000_000}`)
  try {
    expect((await apiCall(admin, 'PATCH', `/data/Inventory.Product/${id}`, { OwnerId: SAM })).status).toBe(200)
    expect((await apiCall(admin, 'PATCH', `/data/Inventory.Product/${id}`, { Price: 125.5, Cost: 55, SupplierNotes: 'rebate 3%' })).status).toBe(200)
    expect((await apiCall(admin, 'PATCH', `/data/Inventory.Product/${id}`, { Cost: 60 })).status).toBe(200)

    await openHistory(admin, id, name)
    const entries = admin.getByTestId('keel-history-entry')
    await expect(entries).toHaveCount(4)
    await expect(entries.first()).toHaveAttribute('data-op', 'update')
    await expect(entries.last()).toHaveAttribute('data-op', 'create')
    const priceChange = entries.nth(1).getByTestId('keel-history-change').filter({ hasText: 'Price' })
    await expect(priceChange).toContainText('100.00')
    await expect(priceChange).toContainText('125.50')
    await expect(entries.nth(1).getByTestId('keel-history-masked')).toHaveText('value hidden')
    await expect(admin.getByTestId('keel-history')).not.toContainText('rebate')
    expect(await seriousViolations(admin), 'history tab').toEqual([])
    await shot(admin, 'h1-history-admin.png')

    // sam (SalesRep, owner): Cost and Supplier Notes are not readable — the Cost-only update disappears, the other loses them.
    const sam = await (await browser.newContext()).newPage()
    await login(sam, 'sam')
    await openHistory(sam, id, name)
    const samEntries = sam.getByTestId('keel-history-entry')
    await expect(samEntries).toHaveCount(3)
    await expect(sam.getByTestId('keel-history')).not.toContainText('Cost')
    await expect(sam.getByTestId('keel-history')).not.toContainText('Supplier')
    await expect(sam.getByTestId('keel-history-masked')).toHaveCount(0)
    await expect(samEntries.first().getByTestId('keel-history-change')).toHaveCount(1)
    expect(await seriousViolations(sam), 'history tab (restricted)').toEqual([])
    await shot(sam, 'h2-history-restricted.png')
  } finally {
    await apiCall(admin, 'DELETE', `/data/Inventory.Product/${id}`)
  }
})

test('History tab is absent where history is denied (Viewer on purchase orders)', async ({ page }) => {
  await login(page, 'victor')
  const orders = await apiCall(page, 'POST', '/data/Inventory.PurchaseOrder/query', { take: 1, select: ['Id', 'Number'] })
  const order = (orders.json as { rows: { Id: string; Number: string }[] }).rows[0]!
  await page.goto(`/Inventory.PurchaseOrder/${order.Id}`)
  await expect(page.getByRole('heading', { level: 1, name: order.Number })).toBeVisible()
  await expect(page.getByRole('heading', { level: 2, name: 'Lines' })).toBeVisible() // aggregated lines render inline
  await expect(page.getByTestId('keel-tab-History')).toHaveCount(0)
  expect((await apiCall(page, 'GET', `/data/Inventory.PurchaseOrder/${order.Id}/history`)).status).toBe(403)
})
