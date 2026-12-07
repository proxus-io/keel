import { resolve } from 'node:path'
import { expect, test } from '@playwright/test'
import { login, openEntity, rowCount, rows } from './helpers'

/** Screenshots of the main screens (KEEL_SCREENS_DIR, default test-results/screens). */
const dir = process.env.KEEL_SCREENS_DIR ?? resolve(import.meta.dirname, '../../test-results/screens')

test('screenshots: list, grouped list, detail', async ({ page }) => {
  await login(page, 'admin')
  await openEntity(page, 'Product')
  await expect(rowCount(page)).toHaveText('40 rows')
  await page.screenshot({ path: resolve(dir, '1-list.png') })
  await page.getByRole('combobox', { name: 'Group by' }).click()
  await page.getByRole('option', { name: 'Status' }).click()
  await page.getByTestId('keel-group-row').nth(1).click()
  await expect(rows(page).first()).toBeVisible()
  await page.screenshot({ path: resolve(dir, '2-grouped-list.png') })
  await page.getByRole('combobox', { name: 'Group by' }).click()
  await page.getByRole('option', { name: 'Status' }).click()
  await rows(page).first().click()
  await expect(page.getByTestId('pricing-panel')).toBeVisible()
  await page.screenshot({ path: resolve(dir, '3-detail.png') })
})

test('screenshot: telemetry', async ({ page }) => {
  await login(page, 'tina')
  await openEntity(page, 'Sensor Reading')
  await expect(page.getByTestId('keel-telemetry-chart').locator('.recharts-line path.recharts-curve').first()).toBeVisible()
  await expect(page.getByTestId('keel-telemetry-stats').locator('tbody tr').first()).toBeVisible()
  await page.screenshot({ path: resolve(dir, '4-telemetry.png') })
})
