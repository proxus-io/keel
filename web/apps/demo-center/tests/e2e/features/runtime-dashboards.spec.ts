import { expect, test, type APIRequestContext, type FrameLocator, type Page } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * Runtime dashboards (views.runtime-dashboards, views.dashboard-builder, telemetry.live-dashboards) on the seeded documents of
 * DashboardSeed: widgets render as the viewer, role sharing hides Sales KPIs from the viewer, the line guest gets a "no access" stub,
 * kiosk mode drops the chrome, the builder saves versions and restores one, and a reading ingested through the regular API reaches a
 * live widget without a reload. The builder test deletes the dashboards it creates; the live test ingests one reading (Spare Press P2)
 * above the current peak.
 */

const api = process.env.KEEL_E2E_API ?? 'http://localhost:5090/api'
const PLANT = 'dadb0a4d-0000-4000-8000-000000000001'
const SALES = 'dadb0a4d-0000-4000-8000-000000000003'
const SPARE_PRESS = '3ac41e00-0000-4000-8000-000000000007'

// The shell's explicit EN choice wins over a language a persona saved, so captions and number formats are predictable.
test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem('keel.demo.locale', 'en'))
})

const widget = (frame: FrameLocator, id: string) => frame.locator(`[data-testid="keel-dash-widget"][data-widget="${id}"]`)

const token = async (request: APIRequestContext, persona: string): Promise<string> =>
  ((await (await request.post(`${api}/demo/token/${persona}`)).json()) as { token: string }).token

/** The frame of the demo (its URL changes inside the frame, e.g. /_keel/d/new → /_keel/d/{id}/edit). */
const EDIT = /\/_keel\/d\/([0-9a-f-]{36})\/edit/
const demoFrame = (page: Page, path: RegExp) => page.frames().find((f) => path.test(f.url()))

/** Closes the toasts, which cover the right end of the builder's top bar. */
const dismissToasts = async (frame: FrameLocator) => {
  const toasts = frame.locator('.mantine-Notification-root')
  await expect(toasts.first()).toBeVisible()
  for (const close of await toasts.locator('.mantine-Notification-closeButton').all()) await close.click()
  await expect(toasts).toHaveCount(0)
}

/** Saves and waits until the save went through. */
const save = async (frame: FrameLocator) => {
  await frame.getByTestId('keel-dashbuild-save').click()
  await expect(frame.getByTestId('keel-dashbuild-save')).toBeDisabled()
  await dismissToasts(frame)
}

test('telemetry.live-dashboards: the plant overview renders every widget for admin', async ({ page, request }) => {
  const frame = await openFeature(page, 'telemetry.live-dashboards', 'admin')
  await expect(frame.getByTestId('keel-dash-page')).toHaveAttribute('data-dashboard', PLANT)
  for (const id of ['machines', 'vibration', 'temperature', 'load', 'clock', 'help', 'trend', 'bars', 'states', 'alarms'])
    await expect(widget(frame, id)).toBeVisible()
  await expect(widget(frame, 'machines').getByTestId('keel-dash-stat-value')).toHaveText(/^\d+$/)
  await expect(widget(frame, 'trend').getByTestId('keel-dash-timeseries')).toBeVisible()
  // Split series are named per machine (field-config overrides), not by their raw machine id.
  await expect(widget(frame, 'bars').getByTestId('keel-dash-bargauge-row').first()).not.toContainText('3ac41e00')
  await expect(widget(frame, 'bars')).toContainText('Welder W1')
  // The clock shows a shift badge only while the plant (Bursa, TwoShift: Mon–Sat 06:00–22:00 Istanbul) has one, so the
  // expectation follows the business-time API at run time instead of assuming the suite runs during a shift.
  const bursa = 'fac11170-0000-4000-8000-000000000001'
  const bt = (await (await request.get(`${api}/data/Demo.Facility/${bursa}/business-time`, {
    headers: { Authorization: `Bearer ${await token(request, 'admin')}` },
  })).json()) as { shift: { name: string } | null }
  await expect(widget(frame, 'clock').getByTestId('keel-dash-clock-shift')).toHaveCount(bt.shift ? 1 : 0)
  await expect(frame.getByTestId('keel-dash-forbidden')).toHaveCount(0)
})

test('telemetry.live-dashboards: entering edit mode re-mounts the charts without an error', async ({ page }) => {
  const errors: string[] = []
  page.on('pageerror', (e) => errors.push(e.message))
  const frame = await openFeature(page, 'telemetry.live-dashboards', 'admin')
  // uPlot is loaded by now: the builder's charts mount with the cached module (a function, never a state initializer).
  await expect(widget(frame, 'trend').locator('[data-testid="keel-dash-uplot"] canvas')).toBeVisible()
  await frame.getByTestId('keel-dash-edit').click()
  await expect(frame.getByTestId('keel-dashbuild-save')).toBeVisible()
  await expect(widget(frame, 'trend').locator('[data-testid="keel-dash-uplot"] canvas')).toBeVisible()
  expect(errors).toEqual([])
})

test('telemetry.live-dashboards: the line guest gets the Power gauge as a no-access stub', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.live-dashboards', 'lines')
  await expect(widget(frame, 'load').getByTestId('keel-dash-forbidden')).toBeVisible()
  await expect(widget(frame, 'trend').getByTestId('keel-dash-timeseries')).toBeVisible()
  await expect(widget(frame, 'trend').getByTestId('keel-dash-forbidden')).toHaveCount(0)
})

test('telemetry.live-dashboards: the machine detail reads the machine bound to this', async ({ page }) => {
  const frame = await openFeature(page, 'telemetry.live-dashboards', 'admin', 1)
  await expect(frame.getByTestId('keel-dash-context')).toContainText('Machine')
  await expect(frame.getByTestId('keel-dash-context').getByRole('combobox')).toHaveValue('Welder W1')
  await expect(widget(frame, 'temp')).toBeVisible()
  // ECharts draws (a production build whose chart registrations were tree-shaken renders blank canvases).
  await expect(widget(frame, 'temp').getByTestId('keel-dash-echart')).toHaveAttribute('data-rendered', 'true')
  await expect(widget(frame, 'latest').getByTestId('keel-dash-table-row')).toHaveCount(1)
})

test('telemetry.live-dashboards: an ingested reading reaches the live stat without a reload', async ({ page, request }) => {
  // The set is replaced as widgets mount: wait for the PUT that carries the live widgets' keys.
  const subscribed = page.waitForResponse(async (r) => r.url().includes('/api/live/subscriptions') && r.request().method() === 'PUT' && r.ok()
    && ((await r.json()) as { accepted: string[] }).accepted.length > 0)
  const frame = await openFeature(page, 'telemetry.live-dashboards', 'admin')
  const value = widget(frame, 'vibration').getByTestId('keel-dash-stat-value')
  await expect(value).toHaveText(/\d/)
  await subscribed
  // The stat shows the window's peak (1 decimal): a spike above it, through the normal ingest API.
  const peak = Number((await value.innerText()).replace(/[^\d.]/g, ''))
  const reading = Math.floor(peak) + 2.3
  const response = await request.post(`${api}/telemetry/Demo.MachineSignal`, {
    headers: { Authorization: `Bearer ${await token(request, 'admin')}` },
    data: [{ machineId: SPARE_PRESS, signal: 'vibration', value: reading, timestamp: new Date().toISOString() }],
  })
  expect(response.ok()).toBe(true)
  // Shown with grouping once repeated runs push the peak past 1000 ("1,207.3").
  await expect(value).toContainText(new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 }).format(reading), { timeout: 30_000 })
})

test('views.runtime-dashboards: Sales KPIs show enum captions and are shared with managers only', async ({ page }) => {
  const frame = await openFeature(page, 'views.runtime-dashboards', 'manager', 1)
  await expect(frame.getByTestId('keel-dash-page')).toHaveAttribute('data-dashboard', SALES)
  for (const id of ['revenue', 'orders', 'average', 'cancelled', 'customers', 'status', 'regions', 'latest', 'grid'])
    await expect(widget(frame, id)).toBeVisible()
  await expect(widget(frame, 'revenue').getByTestId('keel-dash-stat-value')).toHaveCount(1) // the sum only, no implicit count
  await expect(widget(frame, 'revenue').getByTestId('keel-dash-delta')).toBeVisible()
  await expect(widget(frame, 'latest')).toContainText('Paid') // enum caption, not its number
  await expect(widget(frame, 'grid').getByTestId('keel-dash-list')).toBeVisible()
  for (const id of ['customers', 'status', 'regions'])
    await expect(widget(frame, id).getByTestId('keel-dash-echart')).toHaveAttribute('data-rendered', 'true')

  const list = await openFeature(page, 'views.runtime-dashboards', 'viewer', 0)
  await expect(list.locator(`[data-testid="keel-dashbuild-card"][data-id="${PLANT}"]`)).toBeVisible()
  await expect(list.locator(`[data-testid="keel-dashbuild-card"][data-id="${SALES}"]`)).toHaveCount(0)
  await expect(list.getByTestId('keel-dashbuild-new')).toHaveCount(0) // DenyDashboards: the viewer builds none
  const denied = await openFeature(page, 'views.runtime-dashboards', 'viewer', 1)
  await expect(denied.getByRole('alert')).toBeVisible()
  await expect(denied.getByTestId('keel-dash-page')).toHaveCount(0)
})

test('views.runtime-dashboards: kiosk mode hides the chrome until Esc', async ({ page }) => {
  const frame = await openFeature(page, 'views.runtime-dashboards', 'admin', 2)
  const dash = frame.getByTestId('keel-dash-page')
  await expect(dash).toHaveAttribute('data-kiosk', 'true')
  await expect(frame.getByTestId('keel-dash-header')).toBeHidden()
  await expect(frame.getByTestId('keel-dash-kiosk-exit')).toBeVisible()
  await expect(widget(frame, 'trend')).toBeVisible()
  await frame.getByTestId('keel-dash-kiosk-exit').click()
  await expect(frame.getByTestId('keel-dash-header')).toBeVisible()
  await expect(dash).not.toHaveAttribute('data-kiosk', 'true')
})

test('views.dashboard-builder: create from a template, add a stat, save twice, restore a version', async ({ page, request }) => {
  const title = `E2E dashboard ${Date.now()}`
  try {
    const frame = await openFeature(page, 'views.dashboard-builder', 'admin', 0)
    await expect(frame.getByTestId('keel-dashbuild-topbar')).toBeVisible()
    await frame.getByTestId('keel-dashbuild-title').fill(title)
    await frame.getByTestId('keel-dashbuild-add').click()
    const dialog = frame.getByTestId('keel-dashbuild-add-dialog')
    await dialog.getByTestId('keel-dashbuild-source-entity').click()
    await dialog.getByTestId('keel-dashbuild-entity').filter({ hasText: /^Orders?$/ }).click()
    await dialog.locator('[data-testid="keel-dashbuild-suggestion"][data-type="stat"]').click()
    await expect(dialog).toBeHidden()
    await save(frame)
    await expect.poll(() => demoFrame(page, EDIT)?.url() ?? '').toMatch(EDIT)
    const id = EDIT.exec(demoFrame(page, EDIT)!.url())![1]!

    await frame.getByTestId('keel-dashbuild-title').fill(`${title} (renamed)`)
    await save(frame)
    await frame.getByTestId('keel-dashbuild-more').click()
    await frame.getByTestId('keel-dashbuild-versions').click()
    const drawer = frame.getByTestId('keel-dashbuild-versions-drawer')
    await expect(drawer.getByTestId('keel-dashbuild-version')).toHaveCount(2)
    await drawer.getByTestId('keel-dashbuild-version').last().getByTestId('keel-dashbuild-version-restore').click()
    await frame.getByTestId('keel-dashbuild-version-restore-confirm').click()
    await expect(drawer).toBeHidden()
    await expect(frame.getByTestId('keel-dashbuild-title')).toHaveValue(title)
    // A restore is a new version: 1, 2 and the restored 3.
    await dismissToasts(frame)
    await frame.getByTestId('keel-dashbuild-more').click()
    await frame.getByTestId('keel-dashbuild-versions').click()
    await expect(drawer.getByTestId('keel-dashbuild-version')).toHaveCount(3)

    // The saved dashboard is listed (a personal one).
    const list = await openFeature(page, 'views.dashboard-builder', 'admin', 1)
    await expect(list.locator(`[data-testid="keel-dashbuild-card"][data-id="${id}"]`)).toContainText(title)
  } finally {
    // Delete what this test created, even when it failed half-way.
    const headers = { Authorization: `Bearer ${await token(request, 'admin')}` }
    const listed = (await (await request.get(`${api}/dashboards`, { headers })).json()) as { items: { id: string; title: string }[] }
    for (const item of listed.items.filter((i) => i.title.startsWith(title))) {
      const record = await request.get(`${api}/dashboards/${item.id}`, { headers })
      if (record.ok()) await request.delete(`${api}/dashboards/${item.id}`, { headers: { ...headers, 'If-Match': record.headers().etag ?? '' } })
    }
  }
})
