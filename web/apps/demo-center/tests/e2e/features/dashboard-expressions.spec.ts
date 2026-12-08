import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * Dashboard expressions and transformations (views.dashboard-expressions) on the seeded "Sales and plant analysis" document: expression
 * queries over hidden operands, calculated fields, organize / sort, pivot and a series expression render as the admin; the panel editor
 * checks expressions as you type and shows each transformation step. The editor test discards its changes.
 */

// The shell's explicit EN choice wins over a language a persona saved, so captions and number formats are predictable.
test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem('keel.demo.locale', 'en'))
})

const widget = (frame: FrameLocator, id: string) => frame.locator(`[data-testid="keel-dash-widget"][data-widget="${id}"]`)

test('views.dashboard-expressions: derived values render without problems', async ({ page }) => {
  const frame = await openFeature(page, 'views.dashboard-expressions', 'admin')
  await expect(widget(frame, 'cancelRate').getByTestId('keel-dash-stat-value')).toHaveText(/^\d+(\.\d)?%$/)
  await expect(widget(frame, 'aov').getByTestId('keel-dash-stat-value')).toHaveText(/^[\d,]+$/)
  await expect(widget(frame, 'fahrenheit').getByTestId('keel-dash-stat-value')).toContainText(/\d/)
  await expect(widget(frame, 'regionShare').getByTestId('keel-dash-echart')).toHaveAttribute('data-rendered', /.+/)
  const summary = widget(frame, 'regionSummary').getByTestId('keel-dash-table')
  await expect(summary).toContainText('Revenue')
  await expect(summary).toContainText('Average order')
  await expect(widget(frame, 'regionSummary').getByTestId('keel-dash-table-row')).toHaveCount(4)
  // Pivot: one column per status caption, one row per region caption.
  const matrix = widget(frame, 'matrix').getByTestId('keel-dash-table')
  await expect(matrix).toContainText('Cancelled')
  await expect(matrix).toContainText('North')
  await expect(widget(frame, 'spread').locator('[data-testid="keel-dash-uplot"] canvas')).toBeVisible()
  await expect(widget(frame, 'spread')).toContainText('Press P1')
  await expect(frame.getByTestId('keel-dash-widget-problems')).toHaveCount(0)
})

test('views.dashboard-expressions: the editor checks expressions and shows transformation steps', async ({ page }) => {
  const frame = await openFeature(page, 'views.dashboard-expressions', 'admin', 1)
  await widget(frame, 'cancelRate').click()
  const input = frame.getByTestId('keel-dashbuild-expression-input')
  await expect(input).toHaveValue('$B / $A * 100')
  await input.fill('$B / $X * 100')
  await expect(frame.getByTestId('keel-dashbuild-expression-error')).toContainText('X')
  await input.fill('$B / $A * 100')
  await expect(frame.getByTestId('keel-dashbuild-expression-error')).toHaveCount(0)

  await widget(frame, 'regionSummary').click()
  await frame.getByTestId('keel-dashbuild-transform-tab').click()
  await expect(frame.getByTestId('keel-dashbuild-transform-card')).toHaveCount(3)
  await frame.getByTestId('keel-dashbuild-transform-debug').first().click()
  const debug = frame.getByTestId('keel-dashbuild-transform-debug-view')
  await expect(debug).toContainText('Average')
  await expect(debug).toContainText('North')
})
