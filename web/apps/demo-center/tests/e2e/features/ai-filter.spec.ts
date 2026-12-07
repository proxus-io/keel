import { expect, test, type FrameLocator, type Page } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * integration.ai-filter: the list's "Ask" field turns a sentence into a filter suggestion that opens in the advanced filter builder.
 * Runs offline: the Demo Center host uses its fake AI client in Development (Keel:Ai:Provider = "fake"), which knows the sample
 * sentences; the answers still go through the server's validation for the persona.
 */
const ORDERS = 0 // demo index: "Orders"
const EMPLOYEES = 1 // demo index: "Employees"

async function ask(page: Page, frame: FrameLocator, text: string, status: number) {
  const response = page.waitForResponse((r) => r.url().includes('/api/ai/filter/') && r.request().method() === 'POST')
  const input = frame.getByTestId('keel-ai-filter')
  await input.fill(text)
  await input.press('Enter')
  expect((await response).status()).toBe(status)
}

test('integration.ai-filter: a sentence opens the builder pre-filled; nothing applies until Apply', async ({ page }) => {
  const frame = await openFeature(page, 'integration.ai-filter', 'admin', ORDERS)
  await ask(page, frame, 'paid orders over 1000 from the last 30 days', 200)
  const builder = frame.getByTestId('keel-filter-builder').getByRole('dialog')
  await expect(builder).toBeVisible()
  await expect(builder.getByTestId('keel-ai-suggestion')).toContainText('Paid orders with a total above 1,000')
  await expect(builder.getByTestId('keel-filter-condition')).toHaveCount(3) // Status, Total, Ordered on
  await expect(frame.getByTestId('keel-filter-chip')).toHaveCount(0) // not applied yet
  await builder.getByTestId('keel-filter-apply').click()
  await expect(builder).toHaveCount(0)
  await expect(frame.getByTestId('keel-filter-chip')).toContainText('Paid')
  await expect(frame.getByTestId('keel-filter-chip')).toContainText('1000')
})

test('integration.ai-filter: cancelling the suggestion leaves the list unfiltered', async ({ page }) => {
  const frame = await openFeature(page, 'integration.ai-filter', 'admin', ORDERS)
  await ask(page, frame, 'cancelled or shipped orders in the north region', 200)
  const builder = frame.getByTestId('keel-filter-builder').getByRole('dialog')
  await expect(builder).toBeVisible()
  await builder.getByRole('button', { name: 'Cancel' }).click()
  await expect(builder).toHaveCount(0)
  await expect(frame.getByTestId('keel-filter-chip')).toHaveCount(0)
})

test('integration.ai-filter: a member the viewer cannot read is rejected (422), the admin gets it', async ({ page }) => {
  const viewer = await openFeature(page, 'integration.ai-filter', 'viewer', EMPLOYEES)
  await ask(page, viewer, 'employees earning more than 50000', 422)
  await expect(viewer.getByText(/not available to you/)).toBeVisible()
  await expect(viewer.getByTestId('keel-filter-builder').getByRole('dialog')).toHaveCount(0)

  const admin = await openFeature(page, 'integration.ai-filter', 'admin', EMPLOYEES)
  await ask(page, admin, 'employees earning more than 50000', 200)
  const dialog = admin.getByTestId('keel-filter-builder').getByRole('dialog')
  // The condition lives in inputs (values are not text content): Salary > 50000.
  await expect(dialog.getByTestId('keel-filter-condition')).toHaveCount(1)
  await expect(dialog.getByTestId('keel-filter-field')).toHaveValue('Salary')
  await expect(dialog.getByTestId('keel-filter-value')).toHaveValue('50000')
})

test('integration.ai-filter: an unknown sentence explains that no filter was found', async ({ page }) => {
  const frame = await openFeature(page, 'integration.ai-filter', 'admin', ORDERS)
  await ask(page, frame, 'write me a poem', 422)
  await expect(frame.getByText(/No filter could be derived/)).toBeVisible()
})
