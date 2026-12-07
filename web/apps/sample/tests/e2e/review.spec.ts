import { expect, test, type Request } from '@playwright/test'
import { grid, login, openEntity, rowCount, rows } from './helpers'

/** Regressions of the stage-D review: failing loads must neither loop nor hang, and Refresh must move relative time ranges. */

const isQuery = (r: Request) => r.method() === 'POST' && r.url().endsWith('/query')
const body = (r: Request) => (r.postDataJSON() ?? {}) as { after?: string; groupBy?: string | null; from?: string; to?: string; aggregates?: unknown[] }

test('a failing next page is requested once, then offered as Retry (no request loop)', async ({ page }) => {
  let afterRequests = 0
  await page.route('**/api/data/Inventory.Product/query', async (route) => {
    const request = body(route.request())
    if (typeof request.after === 'string') {
      afterRequests++
      await route.fulfill({ status: 400, contentType: 'application/problem+json', body: JSON.stringify({ status: 400, title: 'Bad Request', detail: 'Invalid cursor.' }) })
      return
    }
    const response = await route.fetch()
    const json = (await response.json()) as { rows?: unknown[]; next?: string | null }
    // Pretend there is a further page so the grid asks for it.
    await route.fulfill({ response, json: Array.isArray(json.rows) ? { ...json, next: 'forged-cursor' } : json })
  })
  await login(page, 'admin')
  await openEntity(page, 'Product')
  await expect(rows(page).first()).toBeVisible()
  const failure = page.getByTestId('keel-next-page-error')
  await expect(failure).toContainText('Invalid cursor.')
  await page.waitForTimeout(2_000) // before the fix: a new request on every render
  expect(afterRequests).toBe(1)

  // Retry of an unusable (4xx) cursor restarts from the first page, which asks for the next page exactly once more.
  await failure.getByRole('button', { name: 'Retry' }).click()
  await expect.poll(() => afterRequests).toBe(2)
  await page.waitForTimeout(1_500)
  expect(afterRequests).toBe(2)
  await expect(failure).toBeVisible()
})

test('group rows: a failed load shows an error with Retry, and a failed refresh does not hang on "Loading rows…"', async ({ page }) => {
  let failGroupRows = true
  let groupRowRequests = 0
  await page.route('**/api/data/Inventory.Product/query', async (route) => {
    const request = body(route.request())
    const isGroupRows = !request.groupBy && !request.aggregates && JSON.stringify(request).includes('"Category.Name"')
    if (isGroupRows) {
      groupRowRequests++
      if (failGroupRows) {
        await route.fulfill({ status: 503, contentType: 'application/problem+json', body: JSON.stringify({ status: 503, title: 'Unavailable', detail: 'Database busy.' }) })
        return
      }
    }
    await route.continue()
  })
  await login(page, 'admin')
  await openEntity(page, 'Product')
  await expect(rowCount(page)).toHaveText('40 rows')
  await page.getByRole('combobox', { name: 'Group by' }).click()
  await page.getByRole('option', { name: 'Category' }).click()
  const groups = page.getByTestId('keel-group-row')
  await groups.first().click()

  const more = page.getByTestId('keel-group-more')
  await expect(more).toContainText('Could not load rows: Database busy.')
  await page.waitForTimeout(1_500)
  expect(groupRowRequests).toBe(1) // not retried on every render

  failGroupRows = false
  await more.getByRole('button', { name: 'Retry' }).click()
  await expect(rows(page).first()).toBeVisible()
  await expect(more).toHaveCount(0)

  // Refresh while the database fails: the expanded group reports the error (it used to stay on "Loading rows…" forever).
  failGroupRows = true
  await page.getByRole('button', { name: 'Refresh' }).click()
  await expect(more).toContainText('Could not load rows: Database busy.')
  await expect(page.getByText('Loading rows…')).toHaveCount(0)
  failGroupRows = false
  await more.getByRole('button', { name: 'Retry' }).click()
  await expect(rows(page).first()).toBeVisible()
})

test('Refresh re-anchors the telemetry "Last …" preset to now', async ({ page }) => {
  await page.clock.install()
  await login(page, 'tina')
  const first = page.waitForRequest((r) => isQuery(r) && r.url().includes('/telemetry/') && !body(r).aggregates)
  await openEntity(page, 'Sensor Reading')
  const initial = body(await first)
  await expect(grid(page)).toBeVisible()

  await page.clock.setSystemTime(Date.parse(initial.to!) + 5 * 60_000)
  const refreshed = page.waitForRequest((r) => isQuery(r) && r.url().includes('/telemetry/') && !body(r).aggregates && body(r).to !== initial.to)
  await page.getByRole('button', { name: 'Refresh' }).click()
  const next = body(await refreshed)
  expect(Date.parse(next.to!) - Date.parse(initial.to!)).toBeGreaterThanOrEqual(5 * 60_000)
  expect(Date.parse(next.to!) - Date.parse(next.from!)).toBe(Date.parse(initial.to!) - Date.parse(initial.from!)) // same preset
})
