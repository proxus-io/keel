import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature, rows } from '../helpers'

// Seeded issues (IssueSeed): 10 in Acme, two locked (rows 5 and 8), three without assignee (rows 2, 6, 9). The specs below either
// roll back / preview, or set a value that is idempotent, so the seeded data stays as other runs expect it.

/** The bulk dialog (the test id sits on the Modal root, a zero-size wrapper; its dialog is what becomes visible). */
const dialog = (frame: FrameLocator) => frame.getByTestId('keel-bulk-dialog').getByRole('dialog')

/** Opens Edit selected on every loaded row and adds the member `caption` to the fields to change. */
async function editAll(frame: FrameLocator, caption: string) {
  await expect(rows(frame)).toHaveCount(10)
  await frame.getByTestId('keel-select-all').click()
  await expect(frame.getByTestId('keel-bulk-count')).toContainText('10')
  await frame.getByTestId('keel-bulk-edit').click()
  await expect(dialog(frame)).toBeVisible()
  await dialog(frame).getByTestId('keel-bulk-members').click()
  await frame.getByRole('option', { name: caption, exact: true }).click()
  await closeMemberPicker(frame)
}

/** The member picker (MultiSelect) stays open after a pick and covers the value editors: click outside it to close it. */
const closeMemberPicker = (frame: FrameLocator) => dialog(frame).getByRole('heading').click()

async function choose(frame: FrameLocator, label: string, option: string) {
  await dialog(frame).getByLabel(label, { exact: true }).click()
  await frame.getByRole('option', { name: option, exact: true }).click()
}

test('lists.bulk-edit: manager previews Priority = Urgent, all-or-nothing rolls back, valid-only preview lists the failures', async ({ page }) => {
  const frame = await openFeature(page, 'lists.bulk-edit', 'manager')
  await editAll(frame, 'Priority')
  await choose(frame, 'Priority', 'Urgent')

  await dialog(frame).getByTestId('keel-bulk-preview').click()
  const result = frame.getByTestId('keel-bulk-result')
  await expect(result).toHaveAttribute('data-status', 'preview')
  await expect(frame.getByTestId('keel-bulk-failed')).toContainText('3') // the three issues without assignee
  await expect(frame.getByTestId('keel-bulk-row')).toHaveCount(3)
  await expect(frame.getByTestId('keel-bulk-row').first()).toContainText('An urgent issue needs an assignee.')

  // All or nothing (default): applying changes nothing.
  await dialog(frame).getByTestId('keel-bulk-apply').click()
  await expect(result).toHaveAttribute('data-status', 'rolledBack')

  // Valid rows only, as a dry run: 7 would change, the same 3 are listed.
  await dialog(frame).getByTestId('keel-bulk-mode').getByText('Save the valid rows').click()
  await dialog(frame).getByTestId('keel-bulk-preview').click()
  await expect(result).toHaveAttribute('data-status', 'preview')
  await expect(result).toContainText('7 rows would change')
  await dialog(frame).getByTestId('keel-bulk-close').click()
  await expect(rows(frame).filter({ hasText: 'Urgent' })).toHaveCount(0)
})

test('lists.bulk-edit: manager sets Status = In Progress on two issues with a reason (idempotent)', async ({ page }) => {
  const frame = await openFeature(page, 'lists.bulk-edit', 'manager')
  await expect(rows(frame)).toHaveCount(10)
  for (const title of ['Login page times out', 'Slow search on large tenants'])
    await rows(frame).filter({ hasText: title }).getByRole('checkbox').click()
  await expect(frame.getByTestId('keel-bulk-count')).toContainText('2')
  await frame.getByTestId('keel-bulk-edit').click()
  await dialog(frame).getByTestId('keel-bulk-members').click()
  await frame.getByRole('option', { name: 'Status', exact: true }).click()
  await closeMemberPicker(frame)
  await choose(frame, 'Status', 'In Progress')
  await dialog(frame).getByTestId('keel-bulk-reason').fill('e2e: triage')
  await dialog(frame).getByTestId('keel-bulk-apply').click()
  await expect(frame.getByTestId('keel-bulk-result')).toHaveAttribute('data-status', 'committed')
  await dialog(frame).getByTestId('keel-bulk-close').click()
  await expect(rows(frame).filter({ hasText: 'Login page times out' })).toContainText('In Progress')
})

test('lists.bulk-edit: clerk is not offered Priority and the locked issues are not permitted', async ({ page }) => {
  const frame = await openFeature(page, 'lists.bulk-edit', 'clerk')
  await expect(rows(frame)).toHaveCount(10)
  await frame.getByTestId('keel-select-all').click()
  await frame.getByTestId('keel-bulk-edit').click()
  await dialog(frame).getByTestId('keel-bulk-members').click()
  await expect(frame.getByRole('option', { name: 'Priority', exact: true })).toHaveCount(0)
  await frame.getByRole('option', { name: 'Assignee', exact: true }).click()
  await dialog(frame).getByLabel('Assignee', { exact: true }).fill('Cem')
  await dialog(frame).getByTestId('keel-bulk-preview').click()
  await expect(frame.getByTestId('keel-bulk-result')).toHaveAttribute('data-status', 'preview')
  await expect(frame.getByTestId('keel-bulk-forbidden')).toContainText('2')
  await dialog(frame).getByTestId('keel-bulk-close').click()
})

test('lists.bulk-edit: no bulk edit for viewer, nor for clerk tickets (DenyBulkEdit); admin tickets have it', async ({ page }) => {
  const viewer = await openFeature(page, 'lists.bulk-edit', 'viewer')
  await expect(viewer.getByTestId('keel-grid')).toBeVisible()
  await expect(viewer.getByTestId('keel-bulk-edit')).toHaveCount(0)
  await expect(viewer.getByTestId('keel-select-all')).toHaveCount(0)
  const adminTickets = await openFeature(page, 'logic.validation', 'admin', 1)
  await expect(adminTickets.getByTestId('keel-bulk-edit')).toBeVisible()
  const clerkTickets = await openFeature(page, 'logic.validation', 'clerk', 1)
  await expect(clerkTickets.getByTestId('keel-grid')).toBeVisible()
  await expect(clerkTickets.getByTestId('keel-bulk-edit')).toHaveCount(0)
})
