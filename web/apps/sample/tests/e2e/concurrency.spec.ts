import { expect, test, type Page } from '@playwright/test'
import { apiCall, createProduct, login, shot } from './helpers'

async function openProduct(page: Page, id: string, name: string) {
  await page.goto(`/Inventory.Product/${id}`)
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
}

test('optimistic concurrency: a stale save shows the conflict alert, Reload then saves', async ({ browser }) => {
  const a = await browser.newContext()
  const b = await browser.newContext()
  const pageA = await a.newPage()
  const pageB = await b.newPage()
  const name = `E2E concurrency ${Date.now()}`
  await login(pageA, 'admin')
  const id = await createProduct(pageA, name, `CC-${Date.now() % 1_000_000}`)
  try {
    await login(pageB, 'admin')
    await openProduct(pageA, id, name)
    await openProduct(pageB, id, name)

    // B starts editing (a dirty form is never refreshed by live updates), then A saves first (If-Match with the version both loaded).
    await pageB.getByLabel('Price').fill('222')
    await pageA.getByLabel('Price').fill('111')
    const savedA = pageA.waitForResponse((r) => r.request().method() === 'PATCH')
    await pageA.getByRole('button', { name: 'Save' }).click()
    const responseA = await savedA
    expect(responseA.status()).toBe(200)
    expect(responseA.request().headers()['if-match']).toMatch(/^".+"$/)
    await expect(pageA.getByText('Product was saved.')).toBeVisible()

    // B still has the old version (live updates only announced the change): 409 code "concurrency" and the conflict alert.
    await expect(pageB.getByTestId('keel-remote-change')).toBeVisible()
    await expect(pageB.getByLabel('Price')).toHaveValue('222')
    const savedB = pageB.waitForResponse((r) => r.request().method() === 'PATCH')
    await pageB.getByRole('button', { name: 'Save' }).click()
    expect((await savedB).status()).toBe(409)
    const conflict = pageB.getByTestId('keel-conflict')
    await expect(conflict).toBeVisible()
    await expect(conflict).toContainText('This record was changed by another user')
    await shot(pageB, 'c8-concurrency-conflict.png')

    // Reload shows A's change; B applies its change again and the save succeeds.
    await conflict.getByRole('button', { name: 'Reload' }).click()
    await expect(conflict).toHaveCount(0)
    await expect(pageB.getByLabel('Price')).toHaveValue('111')
    await pageB.getByLabel('Price').fill('222')
    const retried = pageB.waitForResponse((r) => r.request().method() === 'PATCH')
    await pageB.getByRole('button', { name: 'Save' }).click()
    expect((await retried).status()).toBe(200)
    await expect(pageB.getByText('Product was saved.')).toBeVisible()
  } finally {
    await apiCall(pageA, 'DELETE', `/data/Inventory.Product/${id}`)
    await a.close()
    await b.close()
  }
})
