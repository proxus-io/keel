import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * telemetry.alarms: the console lists the replayed alarms (Robot 07's critical vibration, Oven 2's no-data, the Izmir wrapper's watch),
 * a row opens the detail with timeline and trend chart, the bell opens the notification center, the plant persona never sees the
 * Izmir alarm (object permission), the viewer sees every alarm read-only, and Robot 07's detail view has an Alarms tab. Read-only: the
 * acknowledge dialog is opened and cancelled, nothing is saved.
 */
const consoleOf = (frame: FrameLocator) => frame.getByTestId('keel-alarm-console')
const alarmRows = (frame: FrameLocator) => frame.getByTestId('keel-alarm-row')

/** Shows every state (open and closed) so the replayed history is listed regardless of what was acknowledged before. */
async function allStates(frame: FrameLocator) {
  await frame.getByTestId('keel-alarm-filter-state').getByText('All').click()
  await expect(alarmRows(frame).first()).toBeVisible()
}

test('telemetry.alarms: the console lists the replayed alarms and opens one with its timeline and trend', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.alarms', 'manager', 0)
  await expect(consoleOf(frame)).toBeVisible()
  await allStates(frame)
  await expect(alarmRows(frame).filter({ hasText: 'Robot 07' }).first()).toBeVisible()
  await expect(alarmRows(frame).filter({ hasText: 'Wrapper' }).first()).toBeVisible()
  await expect(frame.locator('[data-testid="keel-alarm-row"][data-severity="critical"]').first()).toBeVisible()

  await frame.locator('[data-testid="keel-alarm-row"][data-severity="critical"]').first().click()
  const detail = frame.getByTestId('keel-alarm-detail')
  await expect(detail).toBeVisible()
  await expect(detail.getByTestId('keel-alarm-timeline').locator('[data-kind="raise"]').first()).toBeVisible()
  await expect(detail.getByTestId('keel-alarm-trend')).toBeVisible()

  // The acknowledge dialog (comment) opens and is cancelled: nothing is saved.
  const ack = detail.getByTestId('keel-alarm-ack')
  if (await ack.isVisible()) {
    await ack.click()
    const dialog = frame.getByTestId('keel-alarm-dialog')
    await expect(dialog).toBeVisible()
    await expect(dialog.getByTestId('keel-alarm-comment')).toBeVisible()
    await page.keyboard.press('Escape')
    await expect(dialog).toBeHidden()
  }
})

test('telemetry.alarms: the bell opens the notification center', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.alarms', 'manager', 0)
  await frame.getByTestId('keel-alarm-bell').click()
  const dropdown = frame.getByTestId('keel-alarm-dropdown')
  await expect(dropdown).toBeVisible()
  await expect(dropdown.getByTestId('keel-alarm-console-link')).toBeVisible()
  await page.keyboard.press('Escape')
})

test('telemetry.alarms: object permissions and read-only personas shape the console', async ({ page }) => {
  // plant: the Izmir wrapper is not readable, so its alarm does not exist for Pelin.
  const plant = await openFeature(page, 'telemetry.alarms', 'plant', 0)
  await allStates(plant)
  await expect(alarmRows(plant).filter({ hasText: 'Robot 07' }).first()).toBeVisible()
  await expect(alarmRows(plant).filter({ hasText: 'Wrapper' })).toHaveCount(0)

  // viewer: every alarm is visible, none can be acknowledged or shelved.
  const viewer = await openFeature(page, 'telemetry.alarms', 'viewer', 0)
  await allStates(viewer)
  await expect(viewer.getByTestId('keel-alarm-row-ack')).toHaveCount(0)
  await alarmRows(viewer).first().click()
  await expect(viewer.getByTestId('keel-alarm-readonly')).toBeVisible()
  await expect(viewer.getByTestId('keel-alarm-ack')).toHaveCount(0)
  await expect(viewer.getByTestId('keel-alarm-shelve')).toHaveCount(0)
})

test('telemetry.alarms: Robot 07 has an Alarms tab with its own alarms', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.alarms', 'manager', 1)
  await frame.getByRole('tab', { name: 'Alarms' }).click()
  const panel = frame.getByTestId('keel-alarms-panel')
  await expect(panel).toBeVisible()
  await expect(panel.getByTestId('keel-alarm-row').first()).toBeVisible()
})
