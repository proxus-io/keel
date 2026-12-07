import { expect, test, type APIRequestContext, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

const api = 'http://localhost:5090/api'
const widget = (frame: FrameLocator, id: string) => frame.locator(`[data-testid="keel-dashboard-widget"][data-widget="${id}"]`)

/** Meta's resolved time fields for a persona (dev token from the demo host). */
async function timeOf(request: APIRequestContext, persona: string, device?: string) {
  const { token } = (await (await request.post(`${api}/demo/token/${persona}`)).json()) as { token: string }
  const headers: Record<string, string> = { Authorization: `Bearer ${token}` }
  if (device) headers['X-Keel-Time-Zone'] = device
  const meta = (await (await request.get(`${api}/meta`, { headers })).json()) as Record<string, string>
  return { zone: meta.timeZone, source: meta.timeZoneSource, locale: meta.formatLocale, week: meta.weekStart }
}

test('ui.time-zones: kenji resolves to Tokyo from the claim, carla to Chicago with Sunday weeks', async ({ request }) => {
  expect(await timeOf(request, 'kenji')).toMatchObject({ zone: 'Asia/Tokyo', source: 'claim' })
  expect(await timeOf(request, 'carla')).toMatchObject({ zone: 'America/Chicago', source: 'claim', locale: 'en-US', week: 'sun' })
})

test('ui.time-zones: without a claim or setting the device zone applies; a claim beats it', async ({ request }) => {
  expect(await timeOf(request, 'admin', 'Asia/Kolkata')).toMatchObject({ zone: 'Asia/Kolkata', source: 'device' })
  expect(await timeOf(request, 'kenji', 'Asia/Kolkata')).toMatchObject({ zone: 'Asia/Tokyo', source: 'claim' })
})

for (const persona of ['kenji', 'carla']) {
  test(`ui.time-zones: the dashboard shows every tile for ${persona}`, async ({ page }) => {
    const frame = await openFeature(page, 'ui.time-zones', persona)
    await expect(frame.getByTestId('keel-dashboard')).toHaveAttribute('data-dashboard', 'Demo.TimeZones')
    for (const id of ['Today', 'ThisWeek', 'PlantMonth', 'Last30', 'ThisWeekOrders', 'Fleet']) await expect(widget(frame, id)).toBeVisible()
    await expect(widget(frame, 'Last30').getByTestId('keel-dashboard-kpi-value')).toHaveText(/^\d+$/)
    await expect(widget(frame, 'Fleet').getByTestId('keel-trend')).toBeVisible()
  })
}

test('ui.time-zones: the pinned-zone tile is the same for both personas', async ({ page }) => {
  const value = async (persona: string) => {
    const frame = await openFeature(page, 'ui.time-zones', persona)
    const tile = widget(frame, 'PlantMonth').getByTestId('keel-dashboard-kpi-value')
    await expect(tile).not.toBeEmpty()
    return (await tile.textContent())?.replace(/[^\d]/g, '')
  }
  expect(await value('kenji')).toBe(await value('carla'))
})
