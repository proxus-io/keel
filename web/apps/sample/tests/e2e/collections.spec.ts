import { expect, test, type Page } from '@playwright/test'
import { apiCall, createProduct, login, openEntity, rows, seriousViolations, shot } from './helpers'

async function openProduct(page: Page, id: string, name: string) {
  await page.goto(`/Inventory.Product/${id}`)
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
}

test.describe('collections (master-detail)', () => {
  test('one-to-many: a movement created from the product tab is prefilled and counted', async ({ page }) => {
    const name = `E2E movements ${Date.now()}`
    await login(page, 'admin')
    const productId = await createProduct(page, name, `MOV-${Date.now() % 1_000_000}`)
    let movementId: string | undefined
    try {
      await openProduct(page, productId, name)
      // ProductViews places Movements in the "Stock" tab of tabs:Main (next to the Stock field).
      const tab = page.getByRole('tab', { name: 'Stock', exact: true })
      await expect(tab).toBeVisible()
      await tab.click()
      const collections = page.getByTestId('keel-collection-Movements')
      await expect(collections.getByRole('heading', { level: 2, name: 'Movements' })).toBeVisible()
      await expect(collections.getByTestId('keel-row-count')).toHaveText(/^\d+ rows?$/)
      const before = await collections.getByTestId('keel-row').count()
      // The inverse reference (Product) is not a column of the nested list.
      await expect(collections.locator('thead .keel-header-text', { hasText: /^Product$/ })).toHaveCount(0)
      expect(await seriousViolations(page), 'detail view with collection tabs').toEqual([])
      await shot(page, 'c1-product-movements-tab.png')

      await collections.getByRole('button', { name: 'New' }).click()
      await expect(page).toHaveURL(/\/Inventory\.StockMovement\/new\?.*ProductId=/)
      await expect(page.getByRole('combobox', { name: 'Product' })).toHaveValue(name)
      const warehouse = page.getByRole('combobox', { name: 'Warehouse' })
      await warehouse.click()
      await page.getByRole('option').first().click()
      await page.getByLabel('Quantity').fill('5')
      await shot(page, 'c2-movement-prefilled.png')

      const created = page.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/data\/Inventory\.StockMovement$/.test(r.url()))
      await page.getByRole('button', { name: 'Create' }).click()
      const response = await created
      expect(response.status()).toBe(201)
      expect(response.request().postDataJSON()).toMatchObject({ ProductId: productId, Quantity: 5 })
      movementId = ((await response.json()) as { Id: string }).Id

      // The created movement's breadcrumbs lead back to the product, whose Movements count went up.
      await expect(page).toHaveURL(/\/Inventory\.StockMovement\/[0-9a-f-]{36}\?from=/)
      await page.getByTestId('keel-parent-link').click()
      await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
      await page.getByRole('tab', { name: 'Stock', exact: true }).click()
      await expect(page.getByTestId('keel-collection-Movements').getByTestId('keel-row')).toHaveCount(before + 1)
      await shot(page, 'c3-back-to-product.png')
    } finally {
      if (movementId) await apiCall(page, 'DELETE', `/data/Inventory.StockMovement/${movementId}`)
      await apiCall(page, 'DELETE', `/data/Inventory.Product/${productId}`)
    }
  })

  test('aggregated: purchase order lines are edited inline and saved with the order', async ({ page }) => {
    await login(page, 'admin')
    await openEntity(page, 'Purchase Order')
    await rows(page).first().click()
    const lines = page.getByTestId('keel-lines')
    await expect(lines.getByRole('heading', { level: 2, name: 'Lines' })).toBeVisible()
    const lineRows = lines.getByTestId('keel-line')
    const count = await lineRows.count()
    expect(count).toBeGreaterThan(0)
    const total = page.getByLabel('Order Total')
    const totalBefore = await total.inputValue()
    const quantity = lines.getByRole('textbox', { name: 'Quantity, row 1' })
    const originalQuantity = await quantity.inputValue()
    // Lines are identified by key: after a save the grid shows the server's order (by key), not the order of entry.
    const originalIds: string[] = []
    for (let i = 0; i < count; i++) originalIds.push((await lineRows.nth(i).getAttribute('data-line-id'))!)
    const rowOf = async (find: (id: string | null) => boolean) => {
      for (let i = 0; i < (await lineRows.count()); i++) if (find(await lineRows.nth(i).getAttribute('data-line-id'))) return i + 1
      throw new Error('line not found')
    }

    // Client-side validation on the cell ([Range(1, 100000)]).
    await quantity.fill('0')
    await quantity.blur()
    await expect(quantity).toHaveAttribute('aria-invalid', 'true')
    await expect(lineRows.first().getByText('Must be at least 1')).toBeVisible()
    await quantity.fill(String(Number(originalQuantity) + 1))
    await expect(quantity).not.toHaveAttribute('aria-invalid', 'true')

    // A new line with a product already on the order: the server error lands on that cell (Lines[n].ProductId).
    const used: string[] = []
    for (let i = 1; i <= count; i++) used.push(await lines.getByRole('combobox', { name: `Product, row ${i}` }).inputValue())
    await lines.getByTestId('keel-line-add').click()
    const n = count + 1
    const product = lines.getByRole('combobox', { name: `Product, row ${n}` })
    await product.click()
    await product.fill(used[0]!)
    await page.getByRole('option', { name: used[0]!, exact: true }).click()
    await lines.getByRole('textbox', { name: `Quantity, row ${n}` }).fill('2')
    await lines.getByRole('textbox', { name: `Unit price, row ${n}` }).fill('10')
    const rejected = page.waitForResponse((r) => r.request().method() === 'PATCH')
    await page.getByRole('button', { name: 'Save' }).click()
    const rejectedResponse = await rejected
    expect(rejectedResponse.status()).toBe(400)
    const sent = rejectedResponse.request().postDataJSON() as { Lines: Record<string, unknown>[] }
    expect(sent.Lines).toContainEqual(expect.objectContaining({ Quantity: Number(originalQuantity) + 1 }))
    expect(sent.Lines.every((l) => !('OrderId' in l))).toBe(true)
    await expect(lineRows.nth(n - 1).getByText('This product is already on the order.')).toBeVisible()
    await expect(product).toHaveAttribute('aria-invalid', 'true')
    await shot(page, 'c4-po-line-error.png')

    // Another product: the save succeeds and the order total follows the lines.
    await product.click()
    await product.fill('')
    // The lookup refetches (debounced) for the cleared search: wait until a product not yet on the order is offered.
    const options = page.getByRole('option')
    const unused = async () => (await options.allTextContents()).map((t) => t.trim()).find((t) => t.length > 0 && !used.includes(t))
    await expect.poll(unused).toBeTruthy()
    await page.getByRole('option', { name: (await unused())!, exact: true }).click()
    const saved = page.waitForResponse((r) => r.request().method() === 'PATCH')
    await page.getByRole('button', { name: 'Save' }).click()
    expect((await saved).status()).toBe(200)
    await expect(page.getByText('Purchase Order was saved.')).toBeVisible()
    await expect(total).not.toHaveValue(totalBefore)
    await expect(lineRows).toHaveCount(n)
    await shot(page, 'c5-po-saved.png')

    // Restore the seeded order: remove the added line ($delete) and the original quantity.
    const firstRow = await rowOf((id) => id === originalIds[0])
    await lines.getByRole('textbox', { name: `Quantity, row ${firstRow}` }).fill(originalQuantity)
    await lines.getByRole('button', { name: `Remove row ${await rowOf((id) => !originalIds.includes(id ?? ''))}` }).click()
    const restored = page.waitForResponse((r) => r.request().method() === 'PATCH')
    await page.getByRole('button', { name: 'Save' }).click()
    const restoredResponse = await restored
    expect(restoredResponse.status()).toBe(200)
    expect((restoredResponse.request().postDataJSON() as { Lines: Record<string, unknown>[] }).Lines).toContainEqual(
      expect.objectContaining({ $delete: true }),
    )
    await expect(total).toHaveValue(totalBefore)
    await expect(lineRows).toHaveCount(count)
  })

  test('many-to-many: tags are linked and unlinked on the product Tags tab', async ({ page }) => {
    const name = `E2E tags ${Date.now()}`
    await login(page, 'admin')
    const productId = await createProduct(page, name, `TAG-${Date.now() % 1_000_000}`)
    try {
      await openProduct(page, productId, name)
      await page.getByRole('tab', { name: /^Tags/ }).click()
      await expect(page.getByRole('tab', { name: 'Tags (0)' })).toBeVisible()
      const panel = page.getByTestId('keel-collections')

      await panel.getByTestId('keel-link').click()
      const dialog = page.getByRole('dialog', { name: 'Link Tags' })
      await dialog.getByLabel('Tags to link').click()
      await page.getByRole('option', { name: 'Eco' }).click()
      await page.getByRole('option', { name: 'Fragile' }).click()
      await dialog.getByRole('heading', { name: 'Link Tags' }).click() // close the dropdown
      expect(await seriousViolations(page), 'link dialog').toEqual([])
      await shot(page, 'c6-link-dialog.png')
      const linked = page.waitForResponse((r) => /\/collections\/Tags\/link$/.test(r.url()))
      await dialog.getByTestId('keel-link-confirm').click()
      const linkResponse = await linked
      expect(linkResponse.status()).toBe(200)
      expect(((await linkResponse.json()) as { affected: number }).affected).toBe(2)
      await expect(dialog).toHaveCount(0)
      await expect(page.getByRole('tab', { name: 'Tags (2)' })).toBeVisible()
      await expect(panel.getByTestId('keel-row')).toHaveCount(2)

      const eco = panel.getByTestId('keel-row').filter({ hasText: 'Eco' })
      await eco.getByTestId('keel-row-select').click()
      const unlinked = page.waitForResponse((r) => /\/collections\/Tags\/unlink$/.test(r.url()))
      await panel.getByTestId('keel-unlink').click()
      expect((await unlinked).request().postDataJSON()).toEqual({ ids: [expect.any(String)] })
      await expect(page.getByRole('tab', { name: 'Tags (1)' })).toBeVisible()
      await expect(panel.getByTestId('keel-row')).toHaveCount(1)
      await expect(panel.getByTestId('keel-row').first()).toContainText('Fragile')
      await shot(page, 'c7-tags-after-unlink.png')
    } finally {
      await apiCall(page, 'DELETE', `/data/Inventory.Product/${productId}`)
    }
  })
})
