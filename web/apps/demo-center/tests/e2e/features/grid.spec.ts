import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature, rows } from '../helpers'

// Grid column tools on the named view Demo.Order.Grid.ListView (2,000 seeded Acme orders). The layout lives in the frame's
// localStorage (per view) and in variants; every test starts from a fresh browser context, so nothing leaks between tests.

const header = (frame: FrameLocator, column: string) => frame.locator(`thead th[data-column="${column}"]`)
const columnMenu = async (frame: FrameLocator, column: string) => {
  await header(frame, column).getByTestId('keel-column-menu').click()
  return frame.getByTestId('keel-column-menu-dropdown')
}
const headerOrder = (frame: FrameLocator) =>
  frame.locator('thead th[data-column]').evaluateAll((ths) => ths.map((th) => th.getAttribute('data-column')))

test('lists.grid-columns: default footer totals come from the server and follow the filter', async ({ page }) => {
  const frame = await openFeature(page, 'lists.grid-columns')
  await expect(rows(frame).first()).toBeVisible()
  const footer = frame.getByTestId('keel-grid-footer')
  await expect(footer.locator('[data-column="Number"]')).toHaveAttribute('data-fn', 'count')
  await expect(footer.locator('[data-column="Number"] .keel-total-value')).toHaveText('2,000')
  await expect(footer.locator('[data-column="Total"]')).toHaveAttribute('data-fn', 'sum')
  const total = await footer.locator('[data-column="Total"] .keel-total-value').innerText()

  // A server-side filter changes the totals of the whole filtered set (not only the loaded rows).
  await header(frame, 'Status').getByRole('button', { name: /Filter Status/ }).click()
  await frame.getByRole('checkbox', { name: 'Paid' }).check()
  await frame.getByRole('button', { name: 'Apply' }).click()
  await expect(footer.locator('[data-column="Number"] .keel-total-value')).not.toHaveText('2,000')
  await expect(footer.locator('[data-column="Total"] .keel-total-value')).not.toHaveText(total)
})

test('lists.grid-columns: a total is chosen in the column menu', async ({ page }) => {
  const frame = await openFeature(page, 'lists.grid-columns')
  const menu = await columnMenu(frame, 'Total')
  await menu.getByTestId('keel-total-avg').click()
  await expect(frame.getByTestId('keel-grid-footer').locator('[data-column="Total"]')).toHaveAttribute('data-fn', 'avg')
})

test('lists.grid-columns: resize by keyboard and reset by double-click', async ({ page }) => {
  const frame = await openFeature(page, 'lists.grid-columns')
  const handle = header(frame, 'Number').getByTestId('keel-resize-handle')
  await expect(handle).toHaveAttribute('aria-valuenow', '120')
  await handle.focus()
  await handle.press('ArrowRight')
  await handle.press('Shift+ArrowRight')
  await expect(handle).toHaveAttribute('aria-valuenow', '180')
  await handle.dblclick()
  await expect(handle).toHaveAttribute('aria-valuenow', '120')
})

test('lists.grid-columns: reorder with the column menu and the column chooser, then reset', async ({ page }) => {
  const frame = await openFeature(page, 'lists.grid-columns')
  await expect(rows(frame).first()).toBeVisible()
  const before = await headerOrder(frame)
  expect(before.slice(0, 2)).toEqual(['Number', 'Customer.Name'])

  await (await columnMenu(frame, 'Number')).getByTestId('keel-move-right').click()
  await expect.poll(() => headerOrder(frame)).toEqual([before[1], before[0], ...before.slice(2)])

  await frame.getByRole('button', { name: 'Columns' }).click()
  await frame.locator('.keel-column-choice[data-column="Number"]').getByTestId('keel-column-up').click()
  await expect.poll(() => headerOrder(frame)).toEqual(before)

  await frame.getByTestId('keel-reset-layout').click()
  await expect.poll(() => headerOrder(frame)).toEqual(before)
})

test('lists.grid-columns: a pinned column is sticky with a shadow edge', async ({ page }) => {
  const frame = await openFeature(page, 'lists.grid-columns')
  await (await columnMenu(frame, 'Total')).getByTestId('keel-pin-left').click()
  const th = header(frame, 'Total')
  await expect(th).toHaveAttribute('data-pinned', 'start')
  await expect(th).toHaveClass(/keel-pinned-edge/)
  expect(await headerOrder(frame).then((ids) => ids[0])).toBe('Total')
  await expect(th).toHaveCSS('position', 'sticky')
  await expect(rows(frame).first().locator('td[data-column="Total"]')).toHaveCSS('position', 'sticky')

  await (await columnMenu(frame, 'Total')).getByTestId('keel-unpin').click()
  await expect(th).not.toHaveAttribute('data-pinned', 'start')
})

test('lists.grid-columns: custom cells by alias (status badge colors) and reference links', async ({ page }) => {
  const frame = await openFeature(page, 'lists.grid-columns')
  const first = rows(frame).first()
  await expect(first.locator('td[data-column="Status"] .keel-cell-badge')).toBeVisible()
  const link = first.locator('td[data-column="Customer.Name"] a.keel-cell-link')
  await expect(link).toHaveAttribute('href', /Demo\.Customer\//)
})
