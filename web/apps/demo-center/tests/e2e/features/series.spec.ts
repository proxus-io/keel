import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature, rows } from '../helpers'

/**
 * telemetry.series: time-series properties bound to objects. The Series tab of a machine shows a card (latest value, sparkline) per
 * series and the chart of the selected one; a line shows its rollup over the machines; the LineGuest persona does not see the
 * member-denied Power series anywhere; the machines list shows latest-value columns. Read-only (the signals are seeded 30 days back,
 * every five minutes, up to the host's start).
 */

const MACHINES = 3 // demo index: "Machines (latest values)"
const header = (frame: FrameLocator, column: string) => frame.locator(`thead th[data-column="${column}"]`)
const cells = (frame: FrameLocator, series: string) => frame.locator(`[data-testid="keel-series-cell"][data-series="${series}"]`)
test('telemetry.series: the Series tab of a machine', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.series', 'admin', 0)
  await frame.getByRole('tab', { name: 'Series' }).click()
  const panel = frame.getByTestId('keel-series-panel')
  await expect(panel).toBeVisible()
  const cards = panel.getByTestId('keel-series-card')
  await expect(cards).toHaveCount(3)
  const temperature = cards.filter({ hasText: 'Temperature' })
  await expect(temperature.getByTestId('keel-series-latest')).toContainText('°C')
  await expect(temperature.getByTestId('keel-series-sparkline').locator('path')).toHaveCount(1)
  await expect(panel.getByTestId('keel-trend-chart')).toBeVisible()

  await cards.filter({ hasText: 'Power' }).click()
  await expect(cards.filter({ hasText: 'Power' })).toHaveAttribute('aria-pressed', 'true')
  await expect(panel.getByTestId('keel-trend')).toContainText('Power')
  await expect(panel.getByTestId('keel-trend-error')).toHaveCount(0)
})

test('telemetry.series: a rollup over the machines of a line', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.series', 'admin', 1)
  await frame.getByRole('tab', { name: 'Series' }).click()
  const card = frame.getByTestId('keel-series-card').filter({ hasText: 'Average machine temperature' })
  await expect(card).toBeVisible()
  await expect(card).toContainText('3 related objects')
  await expect(card.getByTestId('keel-series-latest')).toContainText('°C')
})

test('telemetry.series: the LineGuest persona reads the signals but not the denied Power series', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.series', 'lines', 0)
  await frame.getByRole('tab', { name: 'Series' }).click()
  const cards = frame.getByTestId('keel-series-panel').getByTestId('keel-series-card')
  await expect(cards).toHaveCount(2)
  await expect(frame.getByTestId('keel-series-panel')).not.toContainText('Power')
})

test('telemetry.series: graph explorer nodes carry the latest value', async ({ page }) => {
  const frame = await openFeature(page, 'ui.graph-explorer', 'admin', 0)
  const graph = frame.getByTestId('keel-graph')
  const row = graph.getByTestId('keel-graph-row').filter({ hasText: 'Line 1' })
  await row.getByRole('button', { name: 'Expand' }).click()
  const welder = graph.getByTestId('keel-graph-node').filter({ hasText: 'Welder W1' })
  await expect(welder.getByTestId('keel-graph-node-latest')).toContainText('Temperature')
})

test('telemetry.series: latest-value columns on the machines list', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.series', 'admin', MACHINES)
  await expect(rows(frame).first()).toBeVisible()
  await expect(header(frame, 'Temperature')).toBeVisible()
  await expect(header(frame, 'Power')).toBeVisible()
  await expect(header(frame, 'Vibration')).toHaveCount(0) // offered hidden by the default list (column chooser)
  // One batched read for the rendered rows: every machine row gets a value with its unit.
  await expect(cells(frame, 'Temperature').first()).toContainText('°C')
  await expect(cells(frame, 'Power').first()).toContainText('kW')
  await expect(cells(frame, 'Temperature').first()).toHaveAttribute('data-state', /fresh|stale/)
  // Not sortable or filterable: the values are not row data.
  await expect(header(frame, 'Temperature').getByRole('button', { name: /Filter Temperature/ })).toHaveCount(0)
  await expect(header(frame, 'Temperature').locator('.keel-sort-button')).toHaveCount(0)
  await expect(header(frame, 'Name').locator('.keel-sort-button')).toHaveCount(1)

  // The column chooser shows the hidden Vibration column like any other column.
  await frame.getByRole('button', { name: 'Columns' }).click()
  await frame.locator('.keel-column-choice[data-column="Vibration"]').getByRole('checkbox').check()
  await expect(header(frame, 'Vibration')).toBeVisible()
  await expect(cells(frame, 'Vibration').first()).toContainText('mm/s')
})

test('telemetry.series: LineGuest gets no column for the denied Power series', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.series', 'lines', MACHINES)
  await expect(rows(frame).first()).toBeVisible()
  await expect(header(frame, 'Temperature')).toBeVisible()
  await expect(header(frame, 'Power')).toHaveCount(0)
  await expect(cells(frame, 'Power')).toHaveCount(0)
})
