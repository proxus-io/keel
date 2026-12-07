import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature, rowCount, rows } from '../helpers'

/**
 * model.references (advanced lookups): the Publisher's City is a dependent lookup (cities of the publisher's country, computed by the
 * server), with a three-column dropdown, a grid popup (… / F4) and quick-create; plus the list's advanced AND / OR / NOT filter.
 * The publisher itself is never saved (quick-create adds one uniquely named city).
 */
const PUBLISHER = 3 // demo index: "Publisher (cascading city)" (Kalkan Yayınları, Türkiye / Istanbul)
const PUBLISHERS = 4 // demo index: "Publishers" list

const field = (frame: FrameLocator, label: string) => frame.getByLabel(label, { exact: true }).and(frame.locator('input'))

test('model.references: the city dropdown lists only cities of the country, in three columns', async ({ page }) => {
  const frame = await openFeature(page, 'model.references', 'admin', PUBLISHER)
  const city = field(frame, 'City')
  await expect(city).toHaveValue('Istanbul')
  const candidates = page.waitForResponse((r) => r.url().includes('/candidates/CityId') && r.request().method() === 'POST')
  await city.click()
  expect((await candidates).status()).toBe(200)
  const options = frame.getByRole('option')
  await expect(options.filter({ hasText: 'Ankara' })).toHaveCount(1)
  await expect(options.filter({ hasText: 'Berlin' })).toHaveCount(0)
  // Name, country and population columns.
  await expect(options.filter({ hasText: 'Ankara' })).toContainText('Türkiye')
  await page.keyboard.press('Escape')

  // Changing the country clears the city; the candidates follow the new country.
  const country = field(frame, 'Country')
  await country.click()
  await frame.getByRole('option', { name: 'Germany', exact: true }).click()
  await expect(city).toHaveValue('')
  await city.click()
  await expect(frame.getByRole('option').filter({ hasText: 'Berlin' })).toHaveCount(1)
  await expect(frame.getByRole('option').filter({ hasText: 'Ankara' })).toHaveCount(0)
})

test('model.references: F4 opens a searchable, sortable popup; Enter selects', async ({ page }) => {
  const frame = await openFeature(page, 'model.references', 'admin', PUBLISHER)
  const city = field(frame, 'City')
  await city.focus()
  await page.keyboard.press('F4')
  const popup = frame.getByTestId('keel-lookup-popup').getByRole('dialog')
  await expect(popup).toBeVisible()
  await expect(popup.getByTestId('keel-lookup-popup-row')).toHaveCount(4) // the four Turkish cities
  await popup.getByTestId('keel-lookup-popup-sort-Population').click()
  await expect(popup.getByRole('columnheader', { name: /Population/ })).toHaveAttribute('aria-sort', 'ascending')
  await expect(popup.getByTestId('keel-lookup-popup-row').first()).toContainText('Bursa')
  await popup.getByTestId('keel-lookup-popup-search').fill('ank')
  await expect(popup.getByTestId('keel-lookup-popup-row')).toHaveCount(1)
  await page.keyboard.press('Enter')
  await expect(popup).toHaveCount(0)
  await expect(city).toHaveValue('Ankara')

  // Double-click selects too.
  await city.focus()
  await page.keyboard.press('F4')
  await popup.getByTestId('keel-lookup-popup-row').filter({ hasText: 'Izmir' }).dblclick()
  await expect(city).toHaveValue('Izmir')
})

test('model.references: New… creates a city in a dialog and selects it', async ({ page }) => {
  const frame = await openFeature(page, 'model.references', 'admin', PUBLISHER)
  const city = field(frame, 'City')
  await city.click()
  // Every creatable lookup has its own "New…" option: pick the City's.
  await frame.getByRole('option', { name: 'New City…' }).click()
  const dialog = frame.getByTestId('keel-lookup-create').getByRole('dialog')
  await expect(dialog).toBeVisible()
  const name = `Antalya ${Date.now()}`
  // Required fields: the label's accessible name ends with the asterisk.
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name)
  await dialog.getByRole('combobox', { name: /^Country/ }).click()
  await frame.getByRole('option', { name: 'Türkiye', exact: true }).click()
  await dialog.getByTestId('keel-lookup-create-submit').click()
  await expect(dialog).toHaveCount(0)
  await expect(city).toHaveValue(name)
})

test('model.references: the advanced filter combines AND / OR groups and shows an editable chip', async ({ page }) => {
  const frame = await openFeature(page, 'model.references', 'admin', PUBLISHERS)
  await expect(rows(frame)).toHaveCount(3)
  await frame.getByTestId('keel-filter-advanced').click()
  const builder = frame.getByTestId('keel-filter-builder').getByRole('dialog')
  await expect(builder).toBeVisible()
  // Name contains "Verlag" OR Name contains "Press".
  await builder.getByTestId('keel-filter-group-op').getByText('Any of (OR)').click()
  await builder.getByTestId('keel-filter-value').first().fill('Verlag')
  await builder.getByTestId('keel-filter-add-condition').first().click()
  await builder.getByTestId('keel-filter-value').nth(1).fill('Press')
  await builder.getByTestId('keel-filter-apply').click()
  await expect(rows(frame)).toHaveCount(2)
  await expect(frame.getByTestId('keel-filter-chip')).toContainText('Verlag')
  await expect(rowCount(frame)).toContainText('2')

  // NOT on the group inverts it; clearing the chip shows everything again.
  await frame.getByTestId('keel-filter-chip-edit').click()
  await builder.getByTestId('keel-filter-group-not').click()
  await builder.getByTestId('keel-filter-apply').click()
  await expect(rows(frame)).toHaveCount(1)
  await frame.getByTestId('keel-filter-chip-clear').click()
  await expect(rows(frame)).toHaveCount(3)
})
