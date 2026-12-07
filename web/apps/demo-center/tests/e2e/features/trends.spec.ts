import { expect, test, type FrameLocator, type Page } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * telemetry.trends: the readings list switches to a server-bucketed trend view (one line per machine), the asset detail views get a
 * Trends tab filtered to the machine, Oven 2's offline hours stay a gap, the plant persona never sees the Izmir wrapper (object
 * permission) and the viewer never gets Pressure (member permission). Read-only: nothing is saved (the trend mode is a local choice).
 */
const seriesResponse = (page: Page) => page.waitForResponse((r) => /\/api\/telemetry\/Demo\.MachineReading\/series$/.test(r.url()) && r.ok())

/** Persona "viewer" (DemoPersonas.Viewer). */
const VIEWER = 'de000000-0000-4000-8000-000000000005'

/** The `sub` claim of a bearer token (dev tokens are plain JWTs). */
const subject = (authorization: string | undefined): string | null => {
  const payload = authorization?.replace(/^Bearer /, '').split('.')[1]
  if (!payload) return null
  const json = JSON.parse(Buffer.from(payload.replace(/-/g, '+').replace(/_/g, '/'), 'base64').toString('utf8')) as { sub?: string }
  return json.sub ?? null
}

const legend = (frame: FrameLocator) => frame.getByTestId('keel-trend-legend')

async function trendMode(page: Page, frame: FrameLocator) {
  const response = seriesResponse(page)
  await frame.getByTestId('keel-trend-mode').getByText('Trend').click()
  await response
  await expect(frame.getByTestId('keel-trend-chart')).toBeVisible()
}

test('telemetry.trends: the readings list shows one line per machine, with zoom, time zone and CSV', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.trends', 'admin', 0)
  await trendMode(page, frame)
  for (const code of ['IST-ASM-L1-P01', 'IST-ASM-L1-R07', 'IST-PNT-O2', 'IZM-PKG-LA-W']) await expect(legend(frame)).toContainText(code)
  await expect(legend(frame)).not.toContainText('RTM-Q1-CL-C3') // Globex's crane
  await expect(frame.getByTestId('keel-trend-tz')).toContainText('Time zone')

  // Legend toggle hides a line and brings it back.
  const first = frame.getByTestId('keel-trend-legend-0')
  await first.click()
  await expect(first).toHaveAttribute('aria-pressed', 'false')
  await first.click()
  await expect(first).toHaveAttribute('aria-pressed', 'true')

  // Brush zoom: a drag across the plot asks for a narrower window; reset restores the preset.
  const box = await frame.getByTestId('keel-trend-chart').boundingBox()
  expect(box).not.toBeNull()
  if (box) {
    const zoomed = seriesResponse(page)
    await page.mouse.move(box.x + box.width * 0.4, box.y + box.height * 0.5)
    await page.mouse.down()
    await page.mouse.move(box.x + box.width * 0.6, box.y + box.height * 0.5, { steps: 8 })
    await page.mouse.up()
    await zoomed
    await expect(frame.getByTestId('keel-trend-reset')).toBeEnabled()
    await frame.getByTestId('keel-trend-reset').click()
    await expect(frame.getByTestId('keel-trend-reset')).toBeDisabled()
  }

  const download = page.waitForEvent('download')
  await frame.getByTestId('keel-trend-csv').click()
  expect((await download).suggestedFilename()).toMatch(/\.csv$/)
  await frame.getByTestId('keel-trend-mode').getByText('Rows').click() // leave the local choice as it was
})

test('telemetry.trends: Oven 2 has a Trends tab whose 30-day series keeps the offline hours as a gap', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.trends', 'admin', 2)
  // Trends is the asset's only tab, so it is open (and its series loaded) when the detail view renders.
  await frame.getByRole('tab', { name: 'Trends' }).click()
  const panel = frame.getByTestId('keel-trend-panel')
  await expect(panel.getByTestId('keel-trend')).toHaveCount(2) // Temperature, Pressure and vibration

  const month = seriesResponse(page)
  await panel.getByTestId('keel-trend').first().getByTestId('keel-trend-range').getByText('30 days').click()
  const body = (await (await month).json()) as { series: { count: number[] }[] }
  const counts = body.series[0]?.count ?? []
  const firstReading = counts.findIndex((c) => c > 0)
  const lastReading = counts.length - 1 - [...counts].reverse().findIndex((c) => c > 0)
  // An empty bucket between readings: the six offline hours (one per 30-day cycle).
  expect(counts.slice(firstReading, lastReading).some((c) => c === 0)).toBe(true)
  await expect(panel.getByTestId('keel-trend-chart').first()).toBeVisible()
})

test('telemetry.trends: object and member permissions shape the charts', async ({ page }) => {
  // plant: the Izmir wrapper's readings are filtered before aggregation.
  const plant = await openFeature(page, 'telemetry.trends', 'plant', 0)
  await trendMode(page, plant)
  await expect(legend(plant)).toContainText('IST-PNT-O2')
  await expect(legend(plant)).not.toContainText('IZM-PKG-LA-W')
  await plant.getByTestId('keel-trend-mode').getByText('Rows').click()

  // viewer: Pressure is denied, so the Process chart plots only vibration and never asks for Pressure. The listener comes first:
  // the open Trends tab requests its series while the detail view renders (only the viewer's own requests count: the frame may
  // render as the previous persona before it switches).
  const requests: string[] = []
  page.on('request', (r) => {
    if (r.url().endsWith('/series') && subject(r.headers()['authorization']) === VIEWER) requests.push(r.postData() ?? '')
  })
  const viewer = await openFeature(page, 'telemetry.trends', 'viewer', 1)
  await viewer.getByRole('tab', { name: 'Trends' }).click()
  const charts = viewer.getByTestId('keel-trend-panel').getByTestId('keel-trend')
  await expect(charts).toHaveCount(2)
  await expect(charts.nth(1).getByTestId('keel-trend-legend')).toContainText('Vibration')
  await expect(charts.nth(1).getByTestId('keel-trend-legend')).not.toContainText('Pressure')
  await expect.poll(() => requests.length).toBeGreaterThanOrEqual(2)
  for (const body of requests) expect(body).not.toContain('Pressure')
})
