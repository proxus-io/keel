import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature, rows } from '../helpers'

const field = (frame: FrameLocator, member: string) => frame.locator(`.keel-layout-item[data-member="${member}"]`)
const choose = async (frame: FrameLocator, member: string, option: string) => {
  await field(frame, member).locator('input:not([type=hidden])').first().click()
  await frame.getByRole('option', { name: option, exact: true }).click()
}
// Mantine renders a Modal's data-testid on a zero-size root: assert on the content inside it.
const confirmDialog = (frame: FrameLocator) => frame.getByTestId('keel-controller-confirm')

/** ui.controllers (a)+(b)+(d): priority rule, computed default, saving confirmation; the global Copy link only on saved objects. */
test('ui.controllers: entity controller reacts to Priority; saving controller confirms a large estimate', async ({ page }) => {
  const frame = await openFeature(page, 'ui.controllers', 'clerk', 0)
  await expect(field(frame, 'Title')).toBeVisible()
  await expect(frame.getByTestId('keel-client-action-demo.copyLink')).toHaveCount(0) // create form: no object to link to

  await choose(frame, 'Priority', 'Low')
  await expect(field(frame, 'DueOn')).toHaveCount(0)
  await choose(frame, 'Priority', 'Critical')
  await expect(field(frame, 'DueOn')).toBeVisible()
  await expect(field(frame, 'DueOn')).toContainText('required for Critical')
  await expect(field(frame, 'DueOn').locator('input:not([type=hidden])').first()).not.toHaveValue('')

  await frame.getByLabel(/^Code/).fill(`C-${Date.now() % 100000}`)
  await frame.getByLabel(/^Title/).fill('Controller demo')
  await frame.getByLabel(/^Estimate Hours/).fill('60')
  await frame.getByRole('button', { name: 'Create' }).click()
  await expect(confirmDialog(frame)).toBeVisible()
  await frame.getByTestId('keel-controller-confirm-cancel').click()
  await expect(confirmDialog(frame)).toBeHidden()
  await expect(frame.getByText('Reduce the estimate or split the ticket.')).toBeVisible()
  await expect(frame.getByLabel(/^Estimate Hours/)).toHaveValue('60') // still unsaved
})

test('ui.controllers: the global controller adds Copy link to saved objects; a required field stays read-only for viewers', async ({ page }) => {
  const clerk = await openFeature(page, 'ui.controllers', 'clerk', 2)
  await expect(clerk.getByTestId('keel-client-action-demo.copyLink')).toBeVisible()
  await expect(field(clerk, 'DueOn')).toContainText('required for High')

  const viewer = await openFeature(page, 'ui.controllers', 'viewer', 2)
  await expect(field(viewer, 'DueOn')).toContainText('required for High')
  await expect(field(viewer, 'DueOn').locator('input:not([type=hidden])').first()).not.toBeEditable()
})

test('ui.controllers: list controller disables Close on a mixed selection, with the reason', async ({ page }) => {
  const frame = await openFeature(page, 'ui.controllers', 'clerk', 1)
  const close = frame.getByTestId('keel-action-Close')
  // Make sure one closed ticket exists (rerunnable: an already closed T-024 is left as is). Close asks for confirmation first;
  // wait for the dialog and for the row to show Closed, or the open dialog would block the clicks below.
  await frame.getByRole('textbox', { name: 'Search Ticket' }).fill('T-024')
  await expect(rows(frame)).toHaveCount(1)
  const t024 = rows(frame).first()
  if ((await t024.getByRole('cell', { name: 'Closed', exact: true }).count()) === 0) {
    await t024.getByRole('checkbox').check()
    await close.click()
    await frame.getByTestId('keel-action-confirm').click()
    await expect(t024.getByRole('cell', { name: 'Closed', exact: true })).toBeVisible()
  }
  await frame.getByRole('textbox', { name: 'Search Ticket' }).fill('')
  await expect(rows(frame).first()).toBeVisible()

  await rows(frame).filter({ hasText: 'T-024' }).getByRole('checkbox').check()
  await rows(frame).filter({ hasText: 'T-001' }).getByRole('checkbox').check()
  await expect(close).toBeDisabled()
  await expect(close).toHaveAttribute('title', /mixes closed and open tickets/)
  await rows(frame).filter({ hasText: 'T-024' }).getByRole('checkbox').uncheck()
  await expect(close).toBeEnabled()
})
