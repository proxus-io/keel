import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * model.object-sets: the management page (code set read-only, shared sets with counts), the list toolbar's "Object sets" menu applying a
 * set as an inSet chip, the natural-language filter naming a set, and a shared set evaluated with the LineGuest persona's permissions
 * (fewer rows, no error; a set it cannot evaluate is simply not offered). Read-only (no sets are created).
 */
const PAGE = 0 // demo index: "Object sets (management)"
const MACHINES = 1 // demo index: "Machines (Object sets menu)"

const row = (frame: FrameLocator, name: string) => frame.locator(`[data-testid="keel-object-set-row"][data-set="${name}"]`)

test('model.object-sets: the management page lists code and shared sets with the caller’s counts', async ({ page }) => {
  const frame = await openFeature(page, 'model.object-sets', 'admin', PAGE)
  await expect(frame.getByTestId('keel-object-sets')).toBeVisible()
  await expect(row(frame, 'Demo.CriticalWelders')).toHaveAttribute('data-scope', 'code')
  await expect(row(frame, 'Demo.CriticalWelders').getByTestId('keel-object-set-count')).toHaveText('2')
  await expect(row(frame, 'Demo.CriticalWelders').getByTestId('keel-object-set-edit-button')).toHaveCount(0) // read-only
  await expect(row(frame, 'BodyShopMachines').getByTestId('keel-object-set-count')).toHaveText('5')
  await expect(row(frame, 'Line1Manuals')).toContainText('documentedBy')
  await expect(row(frame, 'Line1Manuals').getByTestId('keel-object-set-count')).toHaveText('2')
})

test('model.object-sets: LineGuest evaluates the same shared sets with its own permissions', async ({ page }) => {
  const frame = await openFeature(page, 'model.object-sets', 'lines', PAGE)
  await expect(frame.getByTestId('keel-object-sets')).toBeVisible()
  await expect(row(frame, 'BodyShopMachines').getByTestId('keel-object-set-count')).toHaveText('3') // Line 2 is hidden
  await expect(row(frame, 'Line1Manuals')).toHaveCount(0) // manuals unreadable: the set is unknown to this persona
  await expect(frame.locator('[role="alert"]')).toHaveCount(0)
})

async function applySet(frame: FrameLocator, caption: string) {
  await frame.getByTestId('keel-object-set-menu').click()
  await frame.getByTestId('keel-object-set-dropdown').getByRole('menuitem', { name: new RegExp(caption) }).click()
  await expect(frame.getByTestId('keel-filter-chip')).toContainText(caption)
}

test('model.object-sets: the list menu applies a shared set as a filter chip', async ({ page }) => {
  const frame = await openFeature(page, 'model.object-sets', 'admin', MACHINES)
  await expect(frame.getByTestId('keel-row').first()).toBeVisible()
  await applySet(frame, 'Body Shop machines')
  await expect(frame.getByTestId('keel-row')).toHaveCount(5)
  await frame.getByTestId('keel-filter-chip-edit').click()
  const builder = frame.getByTestId('keel-filter-builder').getByRole('dialog')
  await expect(builder.getByTestId('keel-filter-set')).toHaveCount(1)
  await expect(builder.getByTestId('keel-filter-set-name')).toHaveValue('Body Shop machines')
  await builder.getByRole('button', { name: 'Cancel' }).click()
  await frame.getByTestId('keel-filter-chip-clear').click()
  await expect(frame.getByTestId('keel-filter-chip')).toHaveCount(0)
})

test('model.object-sets: a weaker persona gets fewer rows from the same set, not an error', async ({ page }) => {
  const frame = await openFeature(page, 'model.object-sets', 'lines', MACHINES)
  await expect(frame.getByTestId('keel-row').first()).toBeVisible()
  await applySet(frame, 'Body Shop machines')
  await expect(frame.getByTestId('keel-row')).toHaveCount(3)
  await expect(frame.locator('.mantine-Alert-root[role="alert"]')).toHaveCount(0)
})

test('model.object-sets: the natural-language filter understands set names (Turkish)', async ({ page }) => {
  const frame = await openFeature(page, 'model.object-sets', 'admin', MACHINES)
  const response = page.waitForResponse((r) => r.url().includes('/api/ai/filter/') && r.request().method() === 'POST')
  const input = frame.getByTestId('keel-ai-filter')
  await input.fill("'Kritik kaynak makineleri' kümesindeki makineler")
  await input.press('Enter')
  expect((await response).status()).toBe(200)
  const builder = frame.getByTestId('keel-filter-builder').getByRole('dialog')
  await expect(builder.getByTestId('keel-filter-set')).toHaveCount(1)
  await builder.getByTestId('keel-filter-apply').click()
  await expect(frame.getByTestId('keel-row')).toHaveCount(2) // Welder W1, Welder W2
})
