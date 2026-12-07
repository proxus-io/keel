import { expect, test } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * logic.auto-number: the Number field of a new quote is read-only with the "(auto)" placeholder, the create request never carries it,
 * the response and the detail view show the assigned Q-yyyy-nnnn, and Send → Accept numbers the sales order in the transition commit.
 * Rerunnable: every run creates its own quote.
 */
test('logic.auto-number: (auto) on create, the server assigns the number, Accept numbers the order', async ({ page }) => {
  const frame = await openFeature(page, 'logic.auto-number', 'clerk', 1)
  const number = frame.getByLabel('Number', { exact: true })
  await expect(number).toHaveAttribute('placeholder', '(auto)')
  await expect(number).toHaveAttribute('readonly', '')
  await expect(number).toHaveValue('')
  await frame.getByLabel(/^Title/).fill(`E2E quote ${Date.now()}`)

  const created = page.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/data\/Demo\.Quote$/.test(r.url()))
  await frame.getByRole('button', { name: 'Create' }).click()
  const response = await created
  expect(response.status()).toBe(201)
  expect(response.request().postDataJSON()).not.toHaveProperty('Number')
  const assigned = ((await response.json()) as { Number: string }).Number
  expect(assigned).toMatch(/^Q-\d{4}-\d{4}$/)
  await expect(frame.getByRole('heading', { level: 1, name: assigned })).toBeVisible()
  await expect(frame.getByLabel('Number', { exact: true })).toHaveValue(assigned)
  await expect(frame.getByLabel('Order Number', { exact: true })).toHaveValue('')

  // Send, then Accept: the order number is assigned when the quote is accepted.
  // The "Created" toast covers the state menu button until it auto-closes (hovering pauses it, so move the mouse away first).
  await page.mouse.move(5, 5)
  await expect(frame.getByText('Quote was created.')).toBeHidden({ timeout: 15_000 })
  for (const transition of ['Send', 'Accept']) {
    await frame.getByTestId('keel-state-menu-Status').click()
    await frame.getByTestId(`keel-transition-${transition}`).click()
    await expect(frame.getByTestId('keel-state-badge')).toHaveAttribute('data-state', transition === 'Send' ? 'Sent' : 'Accepted')
  }
  await expect(frame.getByLabel('Order Number', { exact: true })).toHaveValue(/^SO-\d{4}-\d{3}$/)
})

test('logic.auto-number: Globex numbers its quotes with its own counter', async ({ page }) => {
  const globex = await openFeature(page, 'logic.auto-number', 'globex')
  await expect(globex.getByTestId('keel-grid')).toContainText(/Q-\d{4}-0001/)
  await expect(globex.getByTestId('keel-grid')).toContainText(/Q-\d{4}-0002/)
})
