import { expect, test } from '@playwright/test'
import { columnHeader, grid, login, openEntity, rowCount, rows } from './helpers'

const SAM = 'a0000000-0000-4000-8000-000000000006'

test.describe('role-specific UI (meta trimming)', () => {
  test('admin sees the Cost column, New, and the pricing-ratios override panel', async ({ page }) => {
    await login(page, 'admin')
    await openEntity(page, 'Product')
    await expect(rowCount(page)).toHaveText('40 rows')
    await expect(columnHeader(page, 'Cost')).toHaveCount(1)
    await expect(page.getByRole('button', { name: 'New' })).toBeVisible()
    await rows(page).first().click()
    await expect(page.getByLabel('Cost')).toBeVisible()
    await expect(page.getByTestId('pricing-panel')).toBeVisible()
  })

  test('alice (Sales) has no Cost column, no Cost field and no pricing-ratios panel', async ({ page }) => {
    await login(page, 'alice')
    await openEntity(page, 'Product')
    await expect(rowCount(page)).toHaveText('40 rows')
    await expect(grid(page).locator('thead th')).not.toHaveCount(0)
    await expect(columnHeader(page, 'Cost')).toHaveCount(0)
    await expect(columnHeader(page, 'Price')).toHaveCount(1)
    await expect(page.getByRole('button', { name: 'New' })).toBeVisible()
    await rows(page).first().click()
    await expect(page.getByLabel('Price')).toBeVisible()
    await expect(page.getByLabel('Cost')).toHaveCount(0)
    await expect(page.getByTestId('pricing-panel')).toHaveCount(0)
  })

  test('victor (Viewer) has no New / Save / Delete and read-only fields', async ({ page }) => {
    await login(page, 'victor')
    await openEntity(page, 'Product')
    await expect(rowCount(page)).toHaveText('40 rows')
    await expect(columnHeader(page, 'Cost')).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'New' })).toHaveCount(0)
    await rows(page).first().click()
    await expect(page.getByText('Read-only', { exact: true })).toBeVisible()
    // The object's own toolbar (collection tabs below have their own Refresh).
    await expect(page.getByRole('toolbar', { name: 'Product actions' }).getByRole('button', { name: 'Refresh' })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Save' })).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'Delete' })).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'New' })).toHaveCount(0)
    await expect(page.getByLabel('Name')).toHaveAttribute('readonly', '')
    // No navigation entry for telemetry the Viewer cannot read.
    await expect(page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Sensor Reading' })).toHaveCount(0)
  })

  test('sam (SalesRep) sees only his own 10 products and no Cost', async ({ page }) => {
    await login(page, 'sam')
    await openEntity(page, 'Product')
    await expect(rowCount(page)).toHaveText('10 rows')
    await expect(rows(page)).toHaveCount(10)
    await expect(columnHeader(page, 'Cost')).toHaveCount(0)
    const owners = await grid(page).locator('td[data-column="OwnerId"] span[title]').evaluateAll((spans) => spans.map((s) => s.getAttribute('title')))
    expect(owners).toHaveLength(10)
    expect(new Set(owners)).toEqual(new Set([SAM]))
  })

  test('tina (TelemetryOperator) gets the telemetry chart and stats', async ({ page }) => {
    await login(page, 'tina')
    const nav = page.getByRole('navigation', { name: 'Main navigation' })
    await expect(nav.getByRole('link', { name: 'Product' })).toHaveCount(0)
    await openEntity(page, 'Sensor Reading')
    await expect(page.getByRole('radio', { name: 'Last 24 hours' })).toBeChecked()
    // The seed spans ~7 days before the seed time; 30 days keeps the test independent of when it runs.
    await page.getByText('Last 30 days', { exact: true }).click()
    const chart = page.getByTestId('keel-telemetry-chart')
    await expect(chart.locator('.recharts-line path.recharts-curve').first()).toBeVisible()
    await expect(chart).toContainText('humidity')
    await expect(chart).toContainText('temperature')
    const stats = page.getByTestId('keel-telemetry-stats')
    await expect(stats.locator('tbody tr')).toHaveCount(2)
    await expect(rows(page).first()).toBeVisible()
  })
})
