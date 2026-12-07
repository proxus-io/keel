import { expect, test, type FrameLocator, type Page } from '@playwright/test'
import { openFeature, rows } from '../helpers'

// logic.controllers: global logic (locked rows cannot be deleted), interface actions expanded per entity (Lock / Unlock, the clerk's
// Unlock denied through the group id Demo.*.Unlock) and the app action Demo.App.RecalculateKpis (header Actions menu, popup, manager only).
// Idempotent: the app action only reads, the clerk test runs nothing, the vetoed delete changes nothing.

const appAction = 'Demo.App.RecalculateKpis'

async function openPalette(page: Page, frame: FrameLocator) {
  await frame.locator('body').click({ position: { x: 5, y: 5 } })
  await page.keyboard.press('ControlOrMeta+K')
  await expect(frame.getByPlaceholder('Go to, create, recent records, commands…')).toBeVisible()
}

test('logic.controllers: manager runs the app action from the header menu with its popup', async ({ page }) => {
  const frame = await openFeature(page, 'logic.controllers', 'manager', 0)
  await frame.getByTestId('keel-app-actions').click()
  await frame.getByTestId(`keel-app-action-${appAction}`).click()
  const popup = frame.getByTestId('keel-app-action-popup').getByRole('dialog')
  await expect(popup).toBeVisible()
  await popup.getByLabel('Period (days)').fill('7')
  await popup.getByTestId('keel-app-action-run').click()
  await expect(popup).toBeHidden()
  await expect(frame.getByText(/KPIs for the last 7 days: \d+ assets, \d+ changed\./)).toBeVisible()
})

test('logic.controllers: the palette lists the app action for the manager', async ({ page }) => {
  const frame = await openFeature(page, 'logic.controllers', 'manager', 0)
  await openPalette(page, frame)
  await expect(frame.getByTestId(`keel-palette-app:${appAction}`)).toBeVisible()
})

test('logic.controllers: clerk has no app actions and no Unlock (group deny)', async ({ page }) => {
  const frame = await openFeature(page, 'logic.controllers', 'clerk', 0)
  await expect(rows(frame).first()).toBeVisible()
  await expect(frame.getByTestId('keel-app-actions')).toHaveCount(0)

  await rows(frame).filter({ hasText: '34 ABC 101' }).getByRole('checkbox').click()
  await expect(frame.getByRole('button', { name: 'Lock', exact: true })).toBeVisible()
  await expect(frame.getByRole('button', { name: 'Unlock', exact: true })).toHaveCount(0)

  await openPalette(page, frame)
  await expect(frame.getByTestId('keel-palette-go:Demo.Vehicle')).toBeVisible()
  await expect(frame.getByTestId(`keel-palette-app:${appAction}`)).toHaveCount(0)
})

test('logic.controllers: deleting a locked vehicle is vetoed by the global logic', async ({ page }) => {
  const frame = await openFeature(page, 'logic.controllers', 'manager', 2)
  await expect(frame.locator('form')).toBeVisible()
  await frame.getByRole('button', { name: 'Delete', exact: true }).click()
  await frame.getByRole('dialog').getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(frame.getByText('This vehicle is locked and cannot be deleted.').first()).toBeVisible()
})
