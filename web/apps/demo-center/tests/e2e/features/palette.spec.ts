import { expect, test, type FrameLocator, type Page } from '@playwright/test'
import { openFeature, rows } from '../helpers'

// ui.command-palette: Ctrl+K inside the embedded shell. Read-only (navigation and a local MRU only).

const action = (frame: FrameLocator, id: string) => frame.getByTestId(`keel-palette-${id}`)
const search = (frame: FrameLocator) => frame.getByPlaceholder('Go to, create, recent records, commands…')

/** Focuses the frame's document and opens the palette with the shortcut. */
async function openPalette(page: Page, frame: FrameLocator) {
  await frame.locator('body').click({ position: { x: 5, y: 5 } })
  await page.keyboard.press('ControlOrMeta+K')
  await expect(search(frame)).toBeVisible()
}

test('ui.command-palette: clerk navigates and creates only where allowed; the app command is listed', async ({ page }) => {
  const frame = await openFeature(page, 'ui.command-palette', 'clerk', 0)
  await openPalette(page, frame)
  await expect(action(frame, 'go:Demo.Issue')).toBeVisible()
  await expect(action(frame, 'go:Demo.LeaveRequest')).toBeVisible()
  // Not navigable for the clerk (deny-by-default role), no admin pages.
  await expect(action(frame, 'go:Demo.Document')).toHaveCount(0)
  await expect(action(frame, 'go:_keel.users')).toHaveCount(0)
  // Issues: Read | Write | Navigate, no Create; leave requests may be created.
  await expect(action(frame, 'new:Demo.Issue')).toHaveCount(0)
  await expect(action(frame, 'new:Demo.LeaveRequest')).toBeVisible()
  await expect(action(frame, 'demo:themes')).toBeVisible()

  await search(frame).fill('leave')
  await action(frame, 'go:Demo.LeaveRequest').click()
  await expect(search(frame)).toBeHidden()
  await expect(frame.getByTestId('keel-grid')).toBeVisible()
})

test('ui.command-palette: admin gets the admin pages and recent records', async ({ page }) => {
  const frame = await openFeature(page, 'ui.command-palette', 'admin', 0)
  const issue = rows(frame).filter({ hasText: 'Login page times out' })
  await issue.getByText('Login page times out').click()
  await expect(frame.locator('form')).toBeVisible()

  await openPalette(page, frame)
  await expect(action(frame, 'go:_keel.users')).toBeVisible()
  await expect(action(frame, 'go:_keel.security')).toBeVisible()
  const recent = frame.locator('[data-testid^="keel-palette-recent:Demo.Issue:"]')
  await expect(recent.first()).toContainText('Login page times out')

  await search(frame).fill('dark')
  await expect(frame.locator('[data-testid="keel-palette-cmd:scheme"]')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(search(frame)).toBeHidden()
})
