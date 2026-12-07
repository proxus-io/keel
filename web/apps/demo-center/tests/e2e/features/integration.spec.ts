import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { expect, test, type FrameLocator, type Page } from '@playwright/test'
import { openFeature, rowCount } from '../helpers'

const sample = resolve(import.meta.dirname, '../../../public/samples/products-tr.csv')
// The preview / commit counts below hold on freshly seeded data (DEMO_RESET=1); a committed run turns new rows into updates.
const fresh = process.env.DEMO_RESET === '1'

/** Opens Products → Import as `persona`, uploads the sample file and moves to the mapping step. */
async function upload(page: Page, persona: string): Promise<FrameLocator> {
  const frame = await openFeature(page, 'integration.import', persona)
  await frame.getByTestId('keel-import').click()
  // The test id sits on the Modal root (a zero-size wrapper); its dialog is what becomes visible.
  await expect(frame.getByTestId('keel-import-wizard').getByRole('dialog')).toBeVisible()
  await frame.getByTestId('keel-import-file').setInputFiles(sample)
  await expect(frame.getByTestId('keel-import-file-info')).toContainText('products-tr.csv')
  await frame.getByTestId('keel-import-next').click()
  return frame
}

const mapRow = (frame: FrameLocator, header: string) => frame.locator(`[data-testid^="keel-import-map-row-"][data-header="${header}"]`)

test('integration.import: manager maps Turkish headers, previews 15 rows and imports the valid ones', async ({ page }) => {
  const frame = await upload(page, 'manager')
  await expect(mapRow(frame, 'Kategori')).toHaveAttribute('data-member', 'CategoryId')
  await expect(mapRow(frame, 'Kategori').locator('input[aria-label="Match by"]')).toHaveValue('By Name')
  await expect(mapRow(frame, 'Fiyat')).toHaveAttribute('data-member', 'Price')
  await expect(frame.getByTestId('keel-import-number-format').locator('input[value="comma"]')).toBeChecked() // 1.234,56 detected
  await expect(frame.getByTestId('keel-import-key-note')).toContainText('Code')

  await frame.getByTestId('keel-import-preview').click()
  await expect(frame.getByTestId('keel-import-summary-error')).toHaveText('5 with errors')
  if (fresh) {
    await expect(frame.getByTestId('keel-import-summary-new')).toHaveText('8 new')
    await expect(frame.getByTestId('keel-import-summary-update')).toHaveText('2 updates')
  }
  // The Errors filter is preselected: row 7 has the unknown category, the tooltip names it.
  const row7 = frame.getByTestId('keel-import-row-7')
  await expect(row7).toHaveAttribute('data-status', 'error')
  await row7.locator('[data-error="1"]').first().hover()
  await expect(frame.getByRole('tooltip')).toContainText('Elektronk')

  const download = page.waitForEvent('download')
  await frame.getByTestId('keel-import-errors-file').click()
  expect((await download).suggestedFilename()).toBe('products-tr-errors.xlsx')

  const before = Number((await rowCount(frame).innerText()).replace(/\D/g, ''))
  await frame.getByTestId('keel-import-commit').click()
  const counts = frame.getByTestId('keel-import-result-counts')
  await expect(counts).toBeVisible()
  if (fresh) await expect(counts).toContainText('8 created')
  if (fresh) await expect(counts).toContainText('2 updated')
  // textContent, not innerText: the badges are uppercased by CSS, which innerText applies.
  const created = Number(/(\d+) created/.exec((await counts.textContent()) ?? '')?.[1] ?? '0')
  await frame.getByTestId('keel-import-close').click()
  await expect(rowCount(frame)).toHaveText(new RegExp(`^${before + created} rows$`))
  if (fresh) expect(before).toBe(6)
})

test('integration.import: clerk cannot map Price and cannot resolve the Internal category', async ({ page }) => {
  const frame = await upload(page, 'clerk')
  await expect(mapRow(frame, 'Fiyat')).toHaveAttribute('data-member', '') // Price is denied: not offered
  await frame.getByTestId('keel-import-preview').click()
  await expect(frame.getByTestId('keel-import-warning').first()).toBeVisible()
  await frame.getByTestId('keel-import-filter').getByText('All').click()
  const dahili = frame.getByTestId('keel-import-row-5') // P-101 in category "Dahili" (Internal)
  await expect(dahili).toHaveAttribute('data-status', 'error')
  await dahili.locator('[data-error="1"]').first().hover()
  await expect(frame.getByRole('tooltip')).toContainText('Dahili')
  await frame.getByTestId('keel-import-discard').click()
})

test('integration.import: no Import for viewer or for clerk tickets (DenyImport); admin tickets have it', async ({ page }) => {
  const viewer = await openFeature(page, 'integration.import', 'viewer')
  await expect(viewer.getByTestId('keel-grid')).toBeVisible()
  await expect(viewer.getByTestId('keel-import')).toHaveCount(0)
  const adminTickets = await openFeature(page, 'logic.validation', 'admin', 1) // the ticket demo offers clerk and admin
  await expect(adminTickets.getByTestId('keel-import')).toBeVisible()
  const clerkTickets = await openFeature(page, 'logic.validation', 'clerk', 1)
  await expect(clerkTickets.getByTestId('keel-grid')).toBeVisible()
  await expect(clerkTickets.getByTestId('keel-import')).toHaveCount(0)
  // Contracts ([Importable(false)]) have no list demo; ImportLeakTests and the generator tests cover the opt-out.
})

test('integration.import: the empty template is an Excel file named after the entity', async ({ page }) => {
  const frame = await openFeature(page, 'integration.import', 'manager')
  await frame.getByTestId('keel-import').click()
  await frame.getByTestId('keel-import-template').click()
  const download = page.waitForEvent('download')
  await frame.getByTestId('keel-import-template-xlsx').click()
  const file = await download
  expect(file.suggestedFilename()).toBe('Product-template.xlsx')
  const path = await file.path()
  expect(readFileSync(path).subarray(0, 2).toString('latin1')).toBe('PK') // ZIP magic
})

test('integration.import: ayse gets the wizard in Turkish', async ({ page }) => {
  const frame = await openFeature(page, 'integration.import', 'ayse')
  await frame.getByTestId('keel-import').click()
  await expect(frame.getByTestId('keel-import-wizard')).toContainText('Ürün içe aktar')
  await expect(frame.getByTestId('keel-import-wizard')).toContainText('Sütunları eşleştir')
})
