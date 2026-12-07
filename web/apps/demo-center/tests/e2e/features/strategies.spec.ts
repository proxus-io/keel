import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

const FEATURE = 'ui.show-strategies'
const activePanel = (frame: FrameLocator) => frame.locator('[data-testid="keel-tab-panel"][data-active]')
const leaveDialog = (frame: FrameLocator) => frame.getByTestId('keel-leave-dialog').getByRole('dialog')
const source = (frame: FrameLocator, key: string) => frame.getByTestId(`keel-setting-source-${key}`)
const choose = (frame: FrameLocator, key: string, label: string) => frame.getByTestId(`keel-setting-${key}`).getByText(label, { exact: true }).click()

/** The manager's seeded preferences: tabs, details in a drawer; a changed tab is not closed without asking. */
test('ui.show-strategies: manager works in tabs with details in a drawer', async ({ page }) => {
  const frame = await openFeature(page, FEATURE, 'manager', 0)
  await expect(frame.getByTestId('keel-tabs')).toBeVisible()
  await activePanel(frame).getByTestId('keel-row').first().click()
  const drawer = frame.getByTestId('keel-detail-drawer').getByRole('dialog')
  await expect(drawer).toBeVisible()
  // The drawer's detail stays in the list's tab.
  await expect(frame.getByTestId('keel-tab')).toHaveCount(1)
  const pages = drawer.getByLabel(/^Pages/)
  const original = await pages.inputValue()
  await pages.fill(String(Number(original) + 1))
  await expect(frame.getByTestId('keel-tab').first()).toHaveAttribute('data-dirty', 'true')

  // Alt+W closes the active tab (the drawer's overlay covers the strip).
  await pages.press('Alt+KeyW')
  await expect(leaveDialog(frame)).toBeVisible()
  await frame.getByTestId('keel-leave-stay').click()
  await expect(pages).toHaveValue(String(Number(original) + 1))
  await pages.press('Alt+KeyW')
  await frame.getByTestId('keel-leave-discard').click()
  await expect(frame.getByTestId('keel-tabs')).toHaveCount(0)
})

/** Admin keeps the app default (single page) until choosing tabs; inactive tabs keep their unsaved edits. Resets its preferences. */
test('ui.show-strategies: own preferences switch to tabs, kept-alive tabs, reset', async ({ page }) => {
  let frame = await openFeature(page, FEATURE, 'admin', 1)
  await expect(frame.getByTestId('keel-settings-page')).toBeVisible()
  await expect(source(frame, 'ui.viewStrategy')).toHaveAttribute('data-source', 'default')
  await choose(frame, 'ui.viewStrategy', 'In tabs')
  await expect(source(frame, 'ui.viewStrategy')).toHaveAttribute('data-source', 'user')

  try {
    frame = await openFeature(page, FEATURE, 'admin', 0)
    await activePanel(frame).getByTestId('keel-row').first().click()
    await expect(frame.getByTestId('keel-tab')).toHaveCount(2)
    const pages = activePanel(frame).getByLabel(/^Pages/)
    const edited = String(Number(await pages.inputValue()) + 1)
    await pages.fill(edited)
    // Switch to the list tab and back: the form was kept mounted with its unsaved value.
    await frame.getByTestId('keel-tab').first().getByRole('tab').click()
    await expect(activePanel(frame).getByTestId('keel-row').first()).toBeVisible()
    await frame.getByTestId('keel-tab').nth(1).getByRole('tab').click()
    await expect(activePanel(frame).getByLabel(/^Pages/)).toHaveValue(edited)
    await frame.getByTestId('keel-tab').nth(1).getByTestId('keel-tab-close').click()
    await frame.getByTestId('keel-leave-discard').click()
    await expect(frame.getByTestId('keel-tab')).toHaveCount(1)
  } finally {
    frame = await openFeature(page, FEATURE, 'admin', 1)
    await frame.getByTestId('keel-settings-reset-all').click()
    await expect(source(frame, 'ui.viewStrategy')).toHaveAttribute('data-source', 'default')
  }
})

/** Admin locks an organization default: the manager's own drawer preference no longer applies. Resets the organization defaults. */
test('ui.show-strategies: a locked organization default wins over user preferences', async ({ page }) => {
  let admin = await openFeature(page, FEATURE, 'admin', 2)
  await expect(admin.getByTestId('keel-settings-org')).toBeVisible()
  await admin.getByTestId('keel-setting-input-ui.detailOpenMode').click()
  await admin.getByRole('option', { name: 'As a page' }).click()
  await admin.getByTestId('keel-setting-lock-ui.detailOpenMode').check({ force: true })
  await admin.getByTestId('keel-settings-org-save').click()
  await expect(admin.getByText('Settings saved.')).toBeVisible()

  try {
    const manager = await openFeature(page, FEATURE, 'manager', 1)
    await expect(manager.getByTestId('keel-setting-locked-ui.detailOpenMode')).toBeVisible()
    await expect(source(manager, 'ui.detailOpenMode')).toHaveAttribute('data-source', 'tenant')
    // Not locked: the manager's own tabs preference still applies.
    await expect(source(manager, 'ui.viewStrategy')).toHaveAttribute('data-source', 'user')
  } finally {
    admin = await openFeature(page, FEATURE, 'admin', 2)
    await admin.getByTestId('keel-settings-org-reset').click()
    // The modal is fixed-centred in the tall demo frame, below the page viewport: activate its button from the keyboard.
    await admin.getByTestId('keel-settings-org-reset-confirm').press('Enter')
    await expect(admin.getByText('Organization defaults removed.')).toBeVisible()
  }
})
