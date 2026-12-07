import { expect, test } from '@playwright/test'
import { cellNumber, columnHeader, grid, login, openEntity, rowCount, rows } from './helpers'

test('filter + multi-sort + group in the product grid', async ({ page }) => {
  await login(page, 'admin')
  await openEntity(page, 'Product')
  await expect(rowCount(page)).toHaveText('40 rows')

  // Enum "in" filter from the column header.
  await page.getByRole('button', { name: 'Filter Status' }).click()
  await page.getByRole('checkbox', { name: 'Active' }).check()
  const filtered = page.waitForRequest((r) => r.url().endsWith('/query') && JSON.stringify(r.postDataJSON()).includes('"op":"in"'))
  await page.getByRole('button', { name: 'Apply' }).click()
  expect((await filtered).postDataJSON().filter).toEqual({ field: 'Status', op: 'in', values: [1] })
  await expect(rowCount(page)).toHaveText('13 rows')
  await expect(page.getByRole('button', { name: 'Filter Status' })).toHaveAttribute('aria-pressed', 'true')

  // Sort by Price descending (two clicks), then add Name as a secondary sort with Shift+click.
  const price = columnHeader(page, 'Price')
  await price.getByRole('button', { name: 'Price', exact: true }).click()
  await expect(price).toHaveAttribute('aria-sort', 'ascending')
  await price.getByRole('button', { name: 'Price', exact: true }).click()
  await expect(price).toHaveAttribute('aria-sort', 'descending')
  const prices = async () => (await grid(page).locator('td[data-column="Price"]').allInnerTexts()).map(cellNumber)
  await expect.poll(async () => { const p = await prices(); return p.length === 13 && p.every((v, i) => i === 0 || p[i - 1]! >= v) }).toBe(true)
  const multi = page.waitForRequest((r) => r.url().endsWith('/query') && (r.postDataJSON()?.sort?.length ?? 0) === 2)
  await columnHeader(page, 'Name').getByRole('button', { name: 'Name', exact: true }).click({ modifiers: ['Shift'] })
  expect((await multi).postDataJSON().sort).toEqual([{ field: 'Price', desc: true }, { field: 'Name' }])

  // Text filter on Name (startsWith).
  await page.getByRole('button', { name: 'Filter Name' }).click()
  await page.getByRole('combobox', { name: 'Operator' }).click()
  await page.getByRole('option', { name: 'Starts with' }).click()
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Tools')
  await page.getByRole('button', { name: 'Apply' }).click()
  await expect.poll(async () => (await grid(page).locator('td[data-column="Name"]').allInnerTexts()).every((t) => t.startsWith('Tools'))).toBe(true)
  const toolsActive = await rows(page).count()
  expect(toolsActive).toBeGreaterThan(0)
  await page.getByRole('button', { name: /Clear 2 filters/ }).click()
  await expect(rowCount(page)).toHaveText('40 rows')

  // Reference filter through the async lookup (server-side search, filters on the key).
  await page.getByRole('button', { name: 'Filter Category' }).click()
  const lookup = page.getByRole('combobox', { name: 'Category' })
  await lookup.click()
  await lookup.fill('elec')
  await page.getByRole('option', { name: 'Electronics' }).click()
  const byReference = page.waitForRequest((r) => r.url().endsWith('/query') && JSON.stringify(r.postDataJSON()).includes('"field":"CategoryId"'))
  await page.getByRole('button', { name: 'Apply' }).click()
  expect((await byReference).postDataJSON().filter).toMatchObject({ field: 'CategoryId', op: 'eq' })
  await expect(rowCount(page)).toHaveText('7 rows')
  await expect.poll(async () => new Set(await grid(page).locator('td[data-column="Category.Name"]').allInnerTexts())).toEqual(new Set(['Electronics']))
  await page.getByRole('button', { name: /Clear 1 filter/ }).click()
  await expect(rowCount(page)).toHaveText('40 rows')

  // Column visibility and density.
  await page.getByRole('button', { name: 'Columns' }).click()
  await page.getByRole('checkbox', { name: 'Sku' }).uncheck()
  await page.keyboard.press('Escape')
  await expect(columnHeader(page, 'Sku')).toHaveCount(0)
  await page.getByRole('button', { name: 'Columns' }).click()
  await page.getByRole('checkbox', { name: 'Sku' }).check()
  await page.keyboard.press('Escape')
  await expect(columnHeader(page, 'Sku')).toHaveCount(1)
  await page.getByRole('button', { name: 'Density' }).click()
  await page.getByRole('menuitem', { name: 'Compact' }).click()
  await expect(grid(page)).toHaveAttribute('data-density', 'compact')
  await expect.poll(async () => (await rows(page).first().boundingBox())?.height).toBeLessThan(30)
  await page.getByRole('button', { name: 'Density' }).click()
  await page.getByRole('menuitem', { name: 'Standard' }).click()

  // Group by Category: group rows with counts and sums, lazily loaded rows per group.
  await page.getByRole('combobox', { name: 'Group by' }).click()
  await page.getByRole('option', { name: 'Category' }).click()
  const groups = page.getByTestId('keel-group-row')
  await expect(groups).toHaveCount(6)
  await expect(rows(page)).toHaveCount(0)
  const counts = await groups.locator('.mantine-Badge-label').allInnerTexts()
  expect(counts.map(Number).reduce((a, b) => a + b, 0)).toBe(40)
  await expect(groups.first()).toContainText('Σ Price')
  const groupRequest = page.waitForRequest((r) => r.url().endsWith('/query') && JSON.stringify(r.postDataJSON()).includes('"Category.Name"') && !r.postDataJSON().groupBy)
  await groups.first().click()
  const groupFilter = (await groupRequest).postDataJSON().filter
  expect(JSON.stringify(groupFilter)).toContain('"field":"Category.Name"')
  await expect(groups.first()).toHaveAttribute('aria-expanded', 'true')
  await expect(rows(page)).toHaveCount(Number(counts[0]))
  await groups.first().click()
  await expect(rows(page)).toHaveCount(0)
})

test('infinite scrolling loads further keyset pages and keeps the DOM virtualized', async ({ page }) => {
  await login(page, 'tina')
  await openEntity(page, 'Sensor Reading')
  await expect(rowCount(page)).toHaveText(/^200 of /) // default range (24 h) loaded
  const isThirtyDayTotal = (body: { aggregates?: { fn: string }[]; from?: string; to?: string } | null) =>
    body?.aggregates?.[0]?.fn === 'count' && Date.parse(body.to!) - Date.parse(body.from!) > 20 * 86_400_000
  const totals = page.waitForResponse((r) => r.url().endsWith('/query') && isThirtyDayTotal(r.request().postDataJSON()))
  await page.getByText('Last 30 days', { exact: true }).click()
  const total = ((await (await totals).json()) as { groups: { count: number }[] }).groups[0]!.count
  expect(total).toBeGreaterThan(1000)
  await expect(rowCount(page)).toHaveText(`200 of ${total.toLocaleString('en-US')}`)
  for (const expected of [400, 600]) {
    const next = page.waitForRequest((r) => r.url().endsWith('/query') && typeof r.postDataJSON()?.after === 'string')
    await grid(page).evaluate((el) => el.scrollTo({ top: el.scrollHeight }))
    await next
    await expect(rowCount(page)).toHaveText(`${expected} of ${total.toLocaleString('en-US')}`)
  }
  // Only the visible window (+ overscan) is rendered although 600 rows are loaded.
  expect(await rows(page).count()).toBeLessThan(80)
})
