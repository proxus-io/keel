import { expect, test } from '@playwright/test'
import { catalog, demo, openFeature, shot } from './helpers'

// Generic smoke for every non-planned feature: the page renders, the live frame reports ready without a problem alert for the
// default persona, the code panel shows highlighted code, compare frames load; one screenshot per feature.
const features = catalog().filter((f) => f.status !== 'planned')

test('home lists the areas, the tour and the backend status', async ({ page }) => {
  await page.goto('/')
  await expect(page.getByTestId('home')).toBeVisible()
  await expect(page.getByTestId('tour-start.first-entity')).toBeVisible()
  await expect(page.getByTestId('backend-status')).toHaveText(/online/i)
  await shot(page, 'home.png')
})

test('search finds features by surface item and entity id', async ({ page }) => {
  await page.goto('/')
  await page.getByTestId('search-open').click()
  await page.getByPlaceholder('Search features…').fill('DenyMembers')
  await expect(page.getByRole('button', { name: /Member-level permissions/ })).toBeVisible()
  await page.getByPlaceholder('Search features…').fill('Demo.LeaveRequest')
  await expect(page.getByRole('button', { name: /State machine/ })).toBeVisible()
})

for (const f of features) {
  test(`feature ${f.id}`, async ({ page }) => {
    const frame = await openFeature(page, f.id)
    await expect(frame.locator('body')).not.toHaveAttribute('data-demo-problem', '1')
    await expect(page.getByTestId('code-panel').locator('pre').first()).toContainText(/\S/)
    if (f.compare) {
      for (const side of ['compare-left', 'compare-right']) await expect(demo(page, side).locator('body')).toHaveAttribute('data-demo-ready', '1')
    }
    await shot(page, `${f.id}.${f.personas[0]}.png`)
  })
}
