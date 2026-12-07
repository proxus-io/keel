import { expect, test } from '@playwright/test'
import { login, openEntity, rowCount, rows, seriousViolations } from './helpers'

test('no serious or critical axe violations on list and detail views', async ({ page }) => {
  await login(page, 'admin')
  await openEntity(page, 'Product')
  await expect(rowCount(page)).toHaveText('40 rows')
  expect(await seriousViolations(page), 'list view').toEqual([])
  await rows(page).first().click()
  await expect(page.getByTestId('pricing-panel')).toBeVisible()
  expect(await seriousViolations(page), 'detail view').toEqual([])
  await page.getByRole('button', { name: 'Switch to dark theme' }).click()
  await page.mouse.move(700, 600) // let the toggle's tooltip close before scanning
  await expect(page.getByRole('tooltip')).toHaveCount(0)
  expect(await seriousViolations(page), 'detail view (dark)').toEqual([])
  await page.getByRole('link', { name: 'Product', exact: true }).first().click()
  await expect(rowCount(page)).toHaveText('40 rows')
  expect(await seriousViolations(page), 'list view (dark)').toEqual([])
  await page.getByRole('button', { name: 'Switch to light theme' }).click()
})

test('no serious or critical axe violations on the telemetry view', async ({ page }) => {
  await login(page, 'tina')
  await openEntity(page, 'Sensor Reading')
  await expect(page.getByTestId('keel-telemetry-chart')).toBeVisible()
  expect(await seriousViolations(page), 'telemetry view').toEqual([])
})
