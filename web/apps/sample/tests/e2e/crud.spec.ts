import { expect, test } from '@playwright/test'
import { login, openEntity, rowCount, rows } from './helpers'

test('admin creates, edits (PATCH of dirty fields only) and deletes a product', async ({ page }) => {
  const name = `E2E product ${Date.now()}`
  await login(page, 'admin')
  await openEntity(page, 'Product')
  await page.getByRole('button', { name: 'New' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'New Product' })).toBeVisible()

  // Client-side validation from the meta-built zod schema.
  await page.getByRole('button', { name: 'Create' }).click()
  await expect(page.getByText('Required').first()).toBeVisible()

  await page.getByLabel('Name').fill(name)
  await page.getByLabel('Sku').fill('e2e-0001')
  await expect(page.getByLabel('Sku')).toHaveValue('E2E-0001') // custom "sku" editor alias upper-cases
  await page.getByLabel('Price').fill('120')
  await page.getByLabel('Cost').fill('90')
  await page.getByRole('combobox', { name: 'Status' }).click()
  await page.getByRole('option', { name: 'Active' }).click()
  const category = page.getByRole('combobox', { name: 'Category' })
  await category.click()
  await category.fill('Gard')
  await page.getByRole('option', { name: 'Garden' }).click()
  await expect(page.getByTestId('pricing-margin-pct')).toHaveText('25.00 %')
  await expect(page.getByTestId('pricing-markup-pct')).toHaveText('33.33 %')

  const created = page.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/data\/Inventory\.Product$/.test(r.url()))
  await page.getByRole('button', { name: 'Create' }).click()
  const createResponse = await created
  expect(createResponse.status()).toBe(201)
  const body = createResponse.request().postDataJSON() as Record<string, unknown>
  expect(body).toMatchObject({ Name: name, Sku: 'E2E-0001', Price: 120, Cost: 90, Status: 1, OwnerId: 'a0000000-0000-4000-8000-000000000001' })
  await expect(page).toHaveURL(/\/Inventory\.Product\/[0-9a-f-]{36}$/)
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
  await expect(page.getByRole('combobox', { name: 'Category' })).toHaveValue('Garden')
  await expect(page.getByRole('button', { name: 'Copy link' })).toBeVisible() // "actionBar" slot contribution

  // The lookup editor links to the referenced object's detail view.
  await page.getByRole('link', { name: 'Open Category' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Garden' })).toBeVisible()
  await page.goBack()
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()

  // Edit: only the changed member is sent.
  await page.getByLabel('Price').fill('150')
  await expect(page.getByText('Unsaved changes')).toBeVisible()
  await expect(page.getByTestId('pricing-margin-pct')).toHaveText('40.00 %')
  await expect(page.getByTestId('pricing-markup-pct')).toHaveText('66.67 %')
  const patched = page.waitForRequest((r) => r.method() === 'PATCH')
  await page.getByRole('button', { name: 'Save' }).click()
  expect((await patched).postDataJSON()).toEqual({ Price: 150 })
  await expect(page.getByText('Product was saved.')).toBeVisible()
  await expect(page.getByText('Unsaved changes')).toHaveCount(0)

  // Back to the list and find the new product by search.
  await page.getByRole('link', { name: 'Product', exact: true }).first().click()
  await page.getByRole('textbox', { name: 'Search Product' }).fill(name)
  await expect(rowCount(page)).toHaveText('1 row')
  await rows(page).first().click()

  // Delete with the confirmation modal.
  await page.getByRole('button', { name: 'Delete' }).click()
  const dialog = page.getByRole('dialog', { name: 'Delete Product?' })
  await expect(dialog).toBeVisible()
  await dialog.getByRole('button', { name: 'Delete' }).click()
  await expect(page.getByText('Product was deleted.')).toBeVisible()
  await expect(page).toHaveURL(/\/Inventory\.Product$/)
  await page.getByRole('textbox', { name: 'Search Product' }).fill(name)
  await expect(rowCount(page)).toHaveText('0 rows')
})

test('server errors and missing objects are handled gracefully', async ({ page }) => {
  await login(page, 'alice', '/Inventory.Product')
  await expect(rowCount(page)).toHaveText('40 rows')
  // An object that does not exist (or is not accessible) → friendly 404 panel.
  await page.goto('/Inventory.Product/00000000-0000-4000-8000-000000000000')
  await expect(page.getByRole('alert', { name: 'Not found' })).toBeVisible()
  // Server problems carry a trace id (W3C trace id of the request) to quote in a support request.
  await expect(page.getByTestId('problem-trace-id')).toHaveText(/^Trace id: \S{8,}$/)
  // An unknown entity → same answer.
  await page.goto('/Nope.Entity')
  await expect(page.getByRole('alert', { name: 'Not found' })).toContainText('Unknown entity.')
  await expect(page.getByTestId('problem-trace-id')).toHaveCount(0) // client-side answer: no server trace
  // Alice may read every product but write only her own (object criteria): a product she does not own opens read-only
  // ($canWrite of GET by id) instead of offering a Save that the server answers with 404.
  await page.goto('/Inventory.Product')
  await page.getByRole('button', { name: 'Filter Owner' }).click()
  await page.getByLabel('Owner (id)').fill('a0000000-0000-4000-8000-000000000001')
  await page.getByRole('button', { name: 'Apply' }).click()
  await expect(rowCount(page)).toHaveText('10 rows')
  const foreign = page.waitForResponse((r) => r.request().method() === 'GET' && /\/api\/data\/Inventory\.Product\/[0-9a-f-]{36}$/.test(r.url()))
  await rows(page).first().click()
  expect(await (await foreign).json()).toMatchObject({ $canWrite: false, $canDelete: false })
  await expect(page.getByText('Read-only', { exact: true })).toBeVisible()
  await expect(page.getByRole('textbox', { name: 'Name', exact: true })).toHaveAttribute('readonly', '')
  await expect(page.getByRole('button', { name: 'Save' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Delete' })).toHaveCount(0)
  // Her own product stays editable.
  await page.goto('/Inventory.Product')
  await page.getByRole('button', { name: 'Filter Owner' }).click()
  await page.getByLabel('Owner (id)').fill('a0000000-0000-4000-8000-000000000002')
  await page.getByRole('button', { name: 'Apply' }).click()
  await rows(page).first().click()
  await expect(page.getByRole('textbox', { name: 'Name', exact: true })).not.toHaveAttribute('readonly', '')
  await expect(page.getByText('Read-only', { exact: true })).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Save' })).toBeVisible()
})
