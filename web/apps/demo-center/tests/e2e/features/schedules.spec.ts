import { expect, test } from '@playwright/test'
import { openFeature } from '../helpers'

test('integration.schedules: admin sees the seeded weekday export and its zone', async ({ page }) => {
  const frame = await openFeature(page, 'integration.schedules', 'admin')
  await expect(frame.getByTestId('schedules-demo')).toBeVisible()
  const row = frame.getByTestId('keel-schedule-row').filter({ hasText: 'Weekday orders export' })
  await expect(row).toBeVisible()
  await expect(row).toContainText('Europe/Istanbul')
})

test('integration.schedules: run now delivers a notification and an e-mail with the export attached', async ({ page }) => {
  const frame = await openFeature(page, 'integration.schedules', 'admin')
  await frame.getByTestId('schedules-run-now').click()
  await expect(frame.getByTestId('schedules-run-result')).toContainText('ok')
  await expect(frame.getByTestId('schedules-mail').first()).toBeVisible({ timeout: 20_000 })
  await frame.getByTestId('schedules-mail').first().click()
  await expect(frame.getByTestId('schedules-mail-attachment').first()).toContainText('.xlsx')
})

test('integration.schedules: subscribing to critical alarms opens the dialog with an interval recurrence', async ({ page }) => {
  const frame = await openFeature(page, 'integration.schedules', 'admin')
  await frame.getByTestId('schedules-subscribe-alarms').click()
  await expect(frame.getByTestId('keel-schedule-name')).toHaveValue(/alarms/i)
  await expect(frame.getByTestId('keel-schedule-minutes')).toBeVisible()
  await expect(frame.getByTestId('keel-schedule-next-runs')).toBeVisible()
})

test('integration.schedules: the orders list offers Export ▸ Schedule…', async ({ page }) => {
  const frame = await openFeature(page, 'integration.schedules', 'admin', 1)
  await frame.getByTestId('keel-export').click()
  await frame.getByTestId('keel-schedule-item').click()
  await expect(frame.getByTestId('keel-schedule-source')).toContainText('Export')
  await expect(frame.getByTestId('keel-schedule-zone')).toBeVisible()
})

test('integration.schedules: the viewer does not see the admin schedule', async ({ page }) => {
  const frame = await openFeature(page, 'integration.schedules', 'viewer')
  await expect(frame.getByTestId('schedules-demo')).toBeVisible()
  await expect(frame.getByTestId('keel-schedule-row').filter({ hasText: 'Weekday orders export' })).toHaveCount(0)
})
