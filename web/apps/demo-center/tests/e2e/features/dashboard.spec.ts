import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

const widget = (frame: FrameLocator, id: string) => frame.locator(`[data-testid="keel-dashboard-widget"][data-widget="${id}"]`)

test('views.dashboard: admin sees every tile (KPIs, charts, latest orders, trend, text)', async ({ page }) => {
  const frame = await openFeature(page, 'views.dashboard', 'admin')
  const dashboard = frame.getByTestId('keel-dashboard')
  await expect(dashboard).toHaveAttribute('data-dashboard', 'Demo.Operations')
  for (const id of ['NewOrders', 'Revenue', 'OpenIssues', 'AverageOrder', 'RevenueByRegion', 'IssuesByStatus', 'LatestOrders', 'About', 'Fleet'])
    await expect(widget(frame, id)).toBeVisible()
  await expect(widget(frame, 'OpenIssues').getByTestId('keel-dashboard-kpi-value')).toHaveText(/^\d+$/)
  await expect(widget(frame, 'RevenueByRegion').getByTestId('keel-dashboard-chart')).toHaveAttribute('data-chart', 'bar')
  await expect(widget(frame, 'IssuesByStatus').getByTestId('keel-dashboard-chart')).toHaveAttribute('data-chart', 'donut')
  await expect(widget(frame, 'LatestOrders').getByTestId('keel-dashboard-list-row')).toHaveCount(5)
  await expect(widget(frame, 'Fleet').getByTestId('keel-trend')).toBeVisible()
  // Markdown is rendered without raw HTML.
  await expect(widget(frame, 'About').locator('strong')).toHaveText('your permissions')

  await frame.getByTestId('keel-dashboard-refresh').click()
  await expect(widget(frame, 'OpenIssues').getByTestId('keel-dashboard-kpi-value')).toHaveText(/^\d+$/)
})

test('views.dashboard: clerk only receives the issue tiles and the text', async ({ page }) => {
  const frame = await openFeature(page, 'views.dashboard', 'clerk')
  await expect(frame.getByTestId('keel-dashboard')).toBeVisible()
  await expect(frame.getByTestId('keel-dashboard-widget')).toHaveCount(3)
  for (const id of ['OpenIssues', 'IssuesByStatus', 'About']) await expect(widget(frame, id)).toBeVisible()
  for (const id of ['NewOrders', 'Revenue', 'LatestOrders', 'Fleet']) await expect(widget(frame, id)).toHaveCount(0)
})
