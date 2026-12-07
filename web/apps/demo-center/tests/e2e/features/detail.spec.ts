import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

const pages = (frame: FrameLocator) => frame.getByLabel(/^Pages/)
const leaveToList = (frame: FrameLocator) => frame.getByTestId('keel-breadcrumbs').getByRole('link', { name: 'Book' }).click()
const dialog = (frame: FrameLocator) => frame.getByTestId('keel-leave-dialog').getByRole('dialog')

/**
 * detail.form: leaving a form with unsaved changes asks Save / Don't save / Cancel. Cancel keeps the typed value, Don't save drops it,
 * Save stores it and then leaves, an invalid value keeps the user on the form. Rerunnable: the stored value moves by one each run.
 */
test('detail.form: unsaved changes guard (cancel, discard, invalid, save)', async ({ page }) => {
  let frame = await openFeature(page, 'detail.form', 'admin', 0)
  const original = Number(await pages(frame).inputValue())
  const next = String(original + 1)

  await pages(frame).fill(next)
  await leaveToList(frame)
  await expect(dialog(frame)).toBeVisible()
  await frame.getByTestId('keel-leave-stay').click()
  await expect(dialog(frame)).toBeHidden()
  await expect(pages(frame)).toHaveValue(next)

  await leaveToList(frame)
  await frame.getByTestId('keel-leave-discard').click()
  await expect(frame.getByTestId('keel-grid')).toBeVisible()
  frame = await openFeature(page, 'detail.form', 'admin', 0)
  await expect(pages(frame)).toHaveValue(String(original))

  // Invalid (Pages must be at least 1): Save in the dialog keeps the user on the form with the field error.
  await pages(frame).fill('0')
  await leaveToList(frame)
  await frame.getByTestId('keel-leave-save').click()
  await expect(dialog(frame)).toBeHidden()
  await expect(pages(frame)).toHaveValue('0')
  await expect(frame.getByTestId('keel-grid')).toHaveCount(0)

  await pages(frame).fill(next)
  await leaveToList(frame)
  await frame.getByTestId('keel-leave-save').click()
  await expect(frame.getByTestId('keel-grid')).toBeVisible()
  frame = await openFeature(page, 'detail.form', 'admin', 0)
  await expect(pages(frame)).toHaveValue(next)

  // A clean form leaves without asking.
  await leaveToList(frame)
  await expect(frame.getByTestId('keel-grid')).toBeVisible()
})
