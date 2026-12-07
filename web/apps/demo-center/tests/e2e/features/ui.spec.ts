import { expect, test } from '@playwright/test'
import { openFeature } from '../helpers'

test('ui.view-override: the named view is wrapped by the override', async ({ page }) => {
  const frame = await openFeature(page, 'ui.view-override')
  await expect(frame.getByTestId('book-override')).toBeVisible()
})

test('ui.editor-alias: Rating uses the custom star editor', async ({ page }) => {
  const frame = await openFeature(page, 'ui.editor-alias')
  await expect(frame.locator('[data-editor="rating"]')).toBeVisible()
})

test('ui.i18n: persona ayse gets Turkish captions from the locale claim', async ({ page }) => {
  const frame = await openFeature(page, 'ui.i18n', 'ayse')
  await expect(frame.getByRole('heading', { name: 'Çalışan' })).toBeVisible()
})

test('code panel: regions are trimmed and the full file toggle shows the rest', async ({ page }) => {
  await openFeature(page, 'security.member')
  const code = page.getByTestId('code-panel')
  await expect(code.locator('pre').first()).toContainText('DenyMembers(Employee.EntityId')
  await expect(code.locator('pre').first()).not.toContainText('#region')
  await code.getByRole('switch', { name: 'Full file' }).dispatchEvent('click') // a sticky header can cover it after scrolling
  await expect(code.locator('pre').first()).toContainText('RoleDefinition.Create(Administrator)')
})
