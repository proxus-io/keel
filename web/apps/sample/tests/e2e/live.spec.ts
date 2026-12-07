import { expect, test, type Page } from '@playwright/test'
import { apiCall, createProduct, login, rowCount, rows, seriousViolations, shot } from './helpers'

/** The signed-in user's subject (oidc-client-ts keeps the user in sessionStorage). */
const subjectOf = (page: Page) =>
  page.evaluate(() => {
    const key = Object.keys(sessionStorage).find((k) => k.startsWith('oidc.user:'))!
    return (JSON.parse(sessionStorage.getItem(key)!) as { profile: { sub: string } }).profile.sub
  })

const versionOf = async (page: Page, id: string) =>
  ((await apiCall(page, 'GET', `/data/Inventory.Product/${id}`)).json as { $version: string }).$version

test.describe('live updates (GET /api/events)', () => {
  test('a rename in one window shows up in the other window\'s list without a reload', async ({ browser }) => {
    const a = await browser.newContext()
    const b = await browser.newContext()
    const admin = await a.newPage()
    const alice = await b.newPage()
    const stamp = Date.now()
    const name = `E2E live ${stamp}`
    await login(admin, 'admin')
    const id = await createProduct(admin, name, `LV-${stamp % 1_000_000}`)
    try {
      await login(alice, 'alice', '/Inventory.Product')
      await expect(alice.getByTestId('keel-live')).toHaveAttribute('data-status', 'connected')
      await alice.getByRole('textbox', { name: 'Search Product' }).fill(name)
      await expect(rowCount(alice)).toHaveText('1 row')
      await expect(rows(alice).first()).toContainText(name)

      await admin.goto(`/Inventory.Product/${id}`)
      await expect(admin.getByRole('heading', { level: 1, name })).toBeVisible()
      await admin.getByLabel('Name').fill(`${name} renamed`)
      await shot(admin, 'l1-edit-window.png')
      let refetched = 0
      alice.on('request', (r) => {
        if (r.method() === 'POST' && r.url().endsWith('/data/Inventory.Product/query')) refetched++
      })
      await admin.getByRole('button', { name: 'Save' }).click()
      await expect(admin.getByText('Product was saved.')).toBeVisible()

      // No reload, no navigation: the stream invalidated the list query, which refetched through the secured API.
      await expect(rows(alice).first()).toContainText(`${name} renamed`, { timeout: 5_000 })
      expect(refetched).toBeGreaterThan(0)
      await shot(alice, 'l2-list-updated-other-window.png')
      await alice.getByTestId('keel-live').hover()
      await expect(alice.getByRole('tooltip')).toHaveText('Live updates on')
      await alice.waitForTimeout(400) // tooltip fade-in
      if (process.env.KEEL_SCREENS_DIR) {
        await alice.screenshot({ path: `${process.env.KEEL_SCREENS_DIR}/l3-live-indicator.png`, clip: { x: 1040, y: 0, width: 400, height: 110 } })
      }
    } finally {
      await apiCall(admin, 'DELETE', `/data/Inventory.Product/${id}`)
      await a.close()
      await b.close()
    }
  })

  test('a dirty form is not overwritten: it shows the "changed by someone else" banner, Reload loads the new values', async ({ browser }) => {
    const a = await browser.newContext()
    const b = await browser.newContext()
    const admin = await a.newPage()
    const alice = await b.newPage()
    const stamp = Date.now()
    const name = `E2E live dirty ${stamp}`
    await login(alice, 'alice')
    // Alice's own product (Sales may edit products it owns).
    const created = await apiCall(alice, 'POST', '/data/Inventory.Product', {
      Name: name, Sku: `LD-${stamp % 1_000_000}`, Price: 100, Cost: 40, OwnerId: await subjectOf(alice),
    })
    expect(created.status).toBe(201)
    const id = (created.json as { Id: string }).Id
    try {
      await login(admin, 'admin')
      await alice.goto(`/Inventory.Product/${id}`)
      await expect(alice.getByRole('heading', { level: 1, name })).toBeVisible()
      await expect(alice.getByTestId('keel-live')).toHaveAttribute('data-status', 'connected')
      await alice.getByLabel('Name').fill(`${name} (typing)`)
      await expect(alice.getByText('Unsaved changes')).toBeVisible()

      const patched = await apiCall(admin, 'PATCH', `/data/Inventory.Product/${id}`, { Price: 150 })
      expect(patched.status).toBe(200)
      const banner = alice.getByTestId('keel-remote-change')
      await expect(banner).toBeVisible({ timeout: 5_000 })
      await expect(banner).toContainText('This record was changed by someone else.')
      await expect(alice.getByLabel('Name')).toHaveValue(`${name} (typing)`)
      await expect(alice.getByLabel('Price')).toHaveValue('100')
      await shot(alice, 'l4-dirty-form-banner.png')
      expect(await seriousViolations(alice)).toEqual([])

      await banner.getByRole('button', { name: 'Reload' }).click()
      await expect(banner).toHaveCount(0)
      await expect(alice.getByLabel('Price')).toHaveValue('150')
      await expect(alice.getByLabel('Name')).toHaveValue(name)

      // A clean form simply follows the change.
      await apiCall(admin, 'PATCH', `/data/Inventory.Product/${id}`, { Price: 175 })
      await expect(alice.getByLabel('Price')).toHaveValue('175', { timeout: 5_000 })
      await expect(banner).toHaveCount(0)
      expect(await versionOf(alice, id)).toBeTruthy()
    } finally {
      await apiCall(admin, 'DELETE', `/data/Inventory.Product/${id}`)
      await a.close()
      await b.close()
    }
  })
})
