import { expect, test } from '@playwright/test'
import { openFeature, rowCount, rows } from '../helpers'

test('security.member: viewer has no Salary column, admin has', async ({ page }) => {
  const admin = await openFeature(page, 'security.member', 'admin')
  await expect(admin.locator('.keel-header-text', { hasText: /^Salary$/ })).toHaveCount(1)
  const viewer = await openFeature(page, 'security.member', 'viewer')
  await expect(viewer.getByTestId('keel-grid')).toBeVisible()
  await expect(viewer.locator('.keel-header-text', { hasText: /^Salary$/ })).toHaveCount(0)
})

test("security.object: rep sees only her own documents and not admin's document", async ({ page }) => {
  const rep = await openFeature(page, 'security.object', 'rep')
  await expect(rowCount(rep)).toHaveText(/^4 rows$/)
  const detail = await openFeature(page, 'security.object', 'rep', 1)
  await expect(detail.getByRole('alert')).toBeVisible()
})

test('tenancy.isolation: Acme and Globex see disjoint customers', async ({ page }) => {
  const admin = await openFeature(page, 'tenancy.isolation', 'admin')
  await expect(rowCount(admin)).toHaveText(/^40 rows$/)
  const globex = await openFeature(page, 'tenancy.isolation', 'globex')
  await expect(rowCount(globex)).toHaveText(/^12 rows$/)
})

test('security.debugger: matrix → Explain (memberDeny) → audited read-only view as → exit; viewer gets no debugger', async ({ page }) => {
  const admin = await openFeature(page, 'security.debugger', 'admin')
  const cell = admin.getByTestId('keel-matrix-cell-Viewer-Demo.Employee')
  await expect(cell).toContainText('−Salary')
  await cell.click()
  await expect(admin.getByTestId('keel-explain-decision')).toHaveAttribute('data-code', 'typeAllow')
  await admin.getByTestId('keel-explain-member-select').click()
  await admin.getByRole('option', { name: /\(Salary\)/ }).click()
  await admin.getByTestId('keel-explain-submit').click()
  await expect(admin.getByTestId('keel-explain-member')).toContainText('memberDeny:Viewer')

  // View as Viewer: banner, no Salary column, no Save; the server rejects writes regardless.
  await admin.getByTestId('keel-view-as-open').click()
  await admin.getByTestId('keel-view-as-reason').fill('e2e: check what Viewer sees')
  await admin.getByTestId('keel-view-as-start').click()
  await expect(admin.getByTestId('keel-view-as-banner')).toContainText('Viewer')
  await expect(admin.getByTestId('keel-grid')).toBeVisible()
  await expect(admin.locator('.keel-header-text', { hasText: /^Salary$/ })).toHaveCount(0)
  await rows(admin).first().click()
  await expect(admin.getByRole('toolbar', { name: 'Employee actions' })).toBeVisible()
  await expect(admin.getByRole('button', { name: /^(Save|Delete)$/ })).toHaveCount(0)

  // Exit: the same screen reloads as the administrator (Save and Delete are back).
  await admin.getByTestId('keel-view-as-exit').click()
  await expect(admin.getByTestId('keel-view-as-banner')).toHaveCount(0)
  await expect(admin.getByRole('toolbar', { name: 'Employee actions' }).getByRole('button', { name: /^Delete$/ })).toBeVisible()

  const viewer = await openFeature(page, 'security.debugger', 'viewer')
  await expect(viewer.getByRole('alert')).toBeVisible()
  await expect(viewer.getByTestId('keel-security-matrix')).toHaveCount(0)
})
