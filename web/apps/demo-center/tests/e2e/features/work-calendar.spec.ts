import { expect, test, type APIRequestContext, type FrameLocator, type Page } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * telemetry.work-calendar: plants in three zones (Bursa / Europe/Istanbul, Berlin / Europe/Berlin, Chicago / America/Chicago) with
 * work calendars. The dashboard counts "this production day" per plant in each plant's own time; a Plant time / My time / UTC switch
 * re-cuts it; a site's detail view shows its local time, production day and shift; the calendar editor shows the shift pattern.
 */

const api = 'http://localhost:5090/api'
const widget = (frame: FrameLocator | Page, id: string) => frame.locator(`[data-testid="keel-dashboard-widget"][data-widget="${id}"]`)

async function tokenOf(request: APIRequestContext, persona: string): Promise<string> {
  return ((await (await request.post(`${api}/demo/token/${persona}`)).json()) as { token: string }).token
}

/** The id of a facility by name, read as `persona` through the regular query API. */
async function facilityId(request: APIRequestContext, persona: string, name: string): Promise<string> {
  const response = await request.post(`${api}/data/Demo.Facility/query`, {
    headers: { Authorization: `Bearer ${await tokenOf(request, persona)}` },
    data: { filter: { field: 'Name', op: 'eq', value: name }, select: ['Id', 'Name'], take: 1 },
  })
  expect(response.ok()).toBe(true)
  const { rows } = (await response.json()) as { rows: { Id: string }[] }
  expect(rows).toHaveLength(1)
  return rows[0]!.Id
}

/** Opens an embed URL directly (one persona, no feature page) and waits for the ready signal. */
async function embed(page: Page, persona: string, path: string) {
  await page.goto(`/embed/${persona}${path}`)
  await expect(page.locator('body')).toHaveAttribute('data-demo-ready', '1')
}

for (const persona of ['kenji', 'carla']) {
  test(`telemetry.work-calendar: the plant time dashboard shows every site's KPI for ${persona}`, async ({ page }) => {
    const frame = await openFeature(page, 'telemetry.work-calendar', persona)
    await expect(frame.getByTestId('keel-dashboard')).toHaveAttribute('data-dashboard', 'Demo.PlantTime')
    for (const id of ['BursaToday', 'BerlinToday', 'ChicagoToday']) {
      await expect(widget(frame, id)).toBeVisible()
      await expect(widget(frame, id).getByTestId('keel-dashboard-kpi-value')).toHaveText(/^[\d.,\s]+$/)
    }
    await expect(widget(frame, 'YesterdayPerPlant')).toBeVisible()
    await expect(widget(frame, 'ShiftTrend').getByTestId('keel-trend')).toBeVisible()
  })
}

test('telemetry.work-calendar: the Plant time / My time / UTC switch changes the zone suffix of the shift trend', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.work-calendar', 'kenji')
  const zoneMode = frame.getByTestId('keel-zone-mode')
  await expect(zoneMode).toBeVisible()
  const suffix = widget(frame, 'ShiftTrend').getByTestId('keel-zone-suffix')

  await zoneMode.getByText('UTC', { exact: true }).click()
  await expect(zoneMode).toHaveAttribute('data-value', 'utc')
  await expect(suffix).toHaveText('· UTC')

  // Kenji's own zone (Asia/Tokyo): no suffix.
  await zoneMode.getByText('My time', { exact: true }).click()
  await expect(zoneMode).toHaveAttribute('data-value', 'viewer')
  await expect(suffix).toHaveCount(0)

  // Plant time across three plants: every site in its own zone.
  await zoneMode.getByText('Plant time', { exact: true }).click()
  await expect(zoneMode).toHaveAttribute('data-value', 'business')
  await expect(suffix).toBeVisible()
  await expect(suffix).not.toHaveText('· UTC')
})

test('telemetry.work-calendar: kenji (Tokyo) sees the local time at the Berlin site', async ({ page, request }) => {
  const id = await facilityId(request, 'kenji', 'Berlin Plant')
  await embed(page, 'kenji', `/Demo.Facility/${id}`)
  const line = page.getByTestId('keel-business-time')
  await expect(line).toBeVisible()
  await expect(line).toHaveAttribute('data-zone', 'Europe/Berlin')
  await expect(line).toContainText('Local time at site')
  await expect(page.getByTestId('keel-business-time-zone')).toContainText('Europe/Berlin')
  await expect(page.getByTestId('keel-business-time-clock')).toHaveText(/\d{1,2}:\d{2}/)
  await expect(page.getByTestId('keel-work-calendar')).toHaveAttribute('data-calendar', 'ThreeShift')
})

test('telemetry.work-calendar: the calendar editor shows the Early, Late and Night shifts (Night crosses midnight)', async ({ page }) => {
  await embed(page, 'admin', '/_keel/calendars')
  const row = page.locator('[data-testid="keel-calendar-row"][data-calendar="ThreeShift"]')
  await expect(row).toBeVisible()
  await row.getByTestId('keel-calendar-edit').click()
  const editor = page.getByTestId('keel-calendar-editor')
  await expect(editor).toHaveAttribute('data-calendar', 'ThreeShift')
  const shifts = editor.getByTestId('keel-calendar-shift')
  await expect(shifts).toHaveCount(3)
  for (const name of ['Early', 'Late', 'Night']) await expect(editor.locator(`[data-testid="keel-calendar-shift"][data-shift="${name}"]`)).toBeVisible()
  await expect(editor.locator('[data-testid="keel-calendar-shift"][data-shift="Night"]').getByTestId('keel-calendar-next-day')).toBeVisible()
  await expect(editor.locator('[data-testid="keel-calendar-shift"][data-shift="Early"]').getByTestId('keel-calendar-next-day')).toHaveCount(0)
  await expect(editor.getByTestId('keel-calendar-day-start')).toHaveValue('06:00')
  await expect(editor.locator('[data-testid="keel-calendar-holiday"][data-holiday="Christmas"]')).toBeVisible()
})
