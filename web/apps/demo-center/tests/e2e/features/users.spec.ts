import { expect, test, type Page } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * security.users: the Acme administrator assigns a role in the database (role source `union` in the demo host) and it applies to the
 * persona's next request; managers have no `Keel.$users`; a deactivated persona is rejected with a valid token; user references show
 * names; only the operator persona reaches the tenant list. Every change made here is reverted, so seeded state stays as it was.
 */

/** Opens an embed URL directly (one persona, no feature page) and waits for the ready signal. */
async function embed(page: Page, persona: string, path: string) {
  await page.goto(`/embed/${persona}${path}`)
  await expect(page.locator('body')).toHaveAttribute('data-demo-ready', '1')
}

/** As admin: opens Tara Trainee in the users page and sets the Viewer checkbox. */
async function setTraineeViewer(page: Page, on: boolean, reason: string) {
  await embed(page, 'admin', '/_keel/users')
  await page.getByTestId('keel-users-search').fill('Tara')
  const row = page.getByTestId('keel-users-row').filter({ hasText: 'Tara Trainee' })
  await expect(row).toHaveCount(1)
  await row.click()
  await expect(page.getByTestId('keel-user-detail')).toBeVisible()
  const viewer = page.locator('[data-testid="keel-user-role"][data-role="Viewer"]')
  await expect(viewer).toBeEnabled()
  if ((await viewer.isChecked()) === on) return
  if (on) await viewer.check()
  else await viewer.uncheck()
  await page.getByTestId('keel-user-reason').fill(reason)
  await page.getByTestId('keel-user-save').click()
  await expect(page.getByText(/Roles saved/)).toBeVisible()
  await expect(page.getByTestId('keel-user-history-entry').first()).toContainText(reason)
}

test('security.users: the feature page renders the users administration as admin', async ({ page }) => {
  const frame = await openFeature(page, 'security.users', 'admin')
  await expect(frame.locator('body')).toHaveAttribute('data-demo-ready', '1')
})

test('security.users: admin assigns Viewer to the trainee, it applies on the next request, then removes it', async ({ page }) => {
  // The trainee (token role Clerk) cannot read orders; the visit also records her in the directory.
  await embed(page, 'trainee', '/Demo.Order')
  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByTestId('keel-grid')).toHaveCount(0)

  await setTraineeViewer(page, true, 'e2e: temporary read access')
  try {
    await embed(page, 'trainee', '/Demo.Order')
    await expect(page.getByTestId('keel-grid')).toBeVisible()
    // My account shows the role and where it comes from.
    await embed(page, 'trainee', '/_keel/account')
    await expect(page.locator('[data-testid="keel-account-role"][data-role="Viewer"]')).toHaveAttribute('data-source', 'database')
    await expect(page.locator('[data-testid="keel-account-role"][data-role="Clerk"]')).toHaveAttribute('data-source', 'token')
  } finally {
    await setTraineeViewer(page, false, 'e2e: revert')
  }
  await embed(page, 'trainee', '/Demo.Order')
  await expect(page.getByTestId('keel-grid')).toHaveCount(0)
})

test('security.users: admin cannot change their own roles or status', async ({ page }) => {
  await embed(page, 'admin', '/_keel/users')
  await page.getByTestId('keel-users-row').filter({ hasText: /^Admin/ }).first().click()
  await expect(page.getByTestId('keel-user-detail')).toBeVisible()
  await expect(page.getByTestId('keel-user-readonly')).toBeVisible()
  await expect(page.getByTestId('keel-user-toggle-active')).toBeDisabled()
})

test('security.users: a manager has no user administration', async ({ page }) => {
  await embed(page, 'manager', '/_keel/users')
  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByTestId('keel-users-table')).toHaveCount(0)
  await embed(page, 'manager', '/Demo.Employee?shell=1')
  await expect(page.getByTestId('keel-nav-security')).toHaveCount(0)
  await expect(page.getByTestId('keel-nav-users')).toHaveCount(0)
  await embed(page, 'admin', '/Demo.Employee?shell=1')
  await expect(page.getByTestId('keel-nav-users')).toBeVisible()
})

test('security.users: a deactivated persona is rejected although its token is valid', async ({ page }) => {
  await embed(page, 'inactive', '/Demo.Employee')
  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByTestId('keel-grid')).toHaveCount(0)
  await embed(page, 'admin', '/_keel/users')
  await page.getByTestId('keel-users-status').getByText('Deactivated').click()
  await expect(page.getByTestId('keel-users-row').filter({ hasText: 'Ines Inactive' })).toHaveCount(1)
})

test('security.users: user references show names instead of ids', async ({ page }) => {
  // Asset 1 is the plant manager's (ResponsibleId = Pelin Plant).
  await embed(page, 'admin', '/Demo.Asset/a55e0000-0000-4000-8000-000000000001')
  await expect(page.getByTestId('keel-user-editor')).toHaveValue('Pelin Plant')
})

test('security.users: only the operator reaches the tenant list', async ({ page }) => {
  await embed(page, 'admin', '/_keel/tenants')
  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByTestId('keel-tenants-table')).toHaveCount(0)
  await embed(page, 'ops', '/_keel/tenants')
  await expect(page.getByTestId('keel-tenants-page')).toBeVisible()
  expect(await page.getByTestId('keel-tenants-row').count()).toBeGreaterThanOrEqual(2)
  await embed(page, 'ops', '/Demo.Employee?shell=1')
  await expect(page.getByTestId('keel-nav-tenants')).toBeVisible()
})
