import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * model.relation-filters: criteria across relations ({"relation":..,"op":"any|none","where":..}) as dashboard saved filters, as the
 * advanced filter's "Related…" condition and from the natural-language filter, with per-hop security for the LineGuest persona.
 * Read-only (no saved variants are left behind).
 */
const BOARD = 0 // demo index: "Machine relations (saved filters)"
const MACHINES = 1 // demo index: "Machines (advanced filter)"

const widget = (frame: FrameLocator, id: string) => frame.locator(`[data-testid="keel-dashboard-widget"][data-widget="${id}"]`)

test('model.relation-filters: dashboard widgets filter across relations', async ({ page }) => {
  const frame = await openFeature(page, 'model.relation-filters', 'admin', BOARD)
  await expect(frame.getByTestId('keel-dashboard')).toHaveAttribute('data-dashboard', 'Demo.MachineRelations')
  // Rows by their first cell (the name): other columns (Feeds) may mention machines of other lines.
  const names = widget(frame, 'OnLine1').getByTestId('keel-dashboard-list-row').locator('td:first-child')
  await expect(names).toHaveCount(3)
  expect((await names.allInnerTexts()).map((n) => n.trim()).sort()).toEqual(['Press P1', 'Spare Press P2', 'Welder W1'])
  await expect(widget(frame, 'FeedsWelder').getByTestId('keel-dashboard-list-row')).toHaveCount(2)
  await expect(widget(frame, 'WithoutManual').getByTestId('keel-dashboard-kpi-value')).toHaveText('1')
  await expect(widget(frame, 'InBodyShop')).toContainText('Line 2')
})

test('model.relation-filters: LineGuest only receives the relations it may traverse', async ({ page }) => {
  const frame = await openFeature(page, 'model.relation-filters', 'lines', BOARD)
  await expect(frame.getByTestId('keel-dashboard')).toBeVisible()
  await expect(widget(frame, 'OnLine1')).toBeVisible()
  await expect(widget(frame, 'FeedsWelder')).toHaveCount(0) // FeedsId unreadable: "feeds" cannot be followed
  await expect(widget(frame, 'WithoutManual')).toHaveCount(0) // manuals unreadable
  await expect(widget(frame, 'InBodyShop')).toContainText('Line 1')
  await expect(widget(frame, 'InBodyShop')).not.toContainText('Line 2') // the hidden line never matches
})

async function relatedLine(frame: FrameLocator, line: string) {
  await frame.getByTestId('keel-filter-advanced').click()
  const builder = frame.getByTestId('keel-filter-builder').getByRole('dialog')
  await expect(builder).toBeVisible()
  await builder.getByTestId('keel-filter-remove').first().click() // the default (empty) condition
  await builder.getByTestId('keel-filter-add-relation').first().click()
  const relation = builder.getByTestId('keel-filter-relation')
  await relation.getByTestId('keel-filter-relation-end').click()
  await frame.getByRole('option', { name: /Installed in/ }).click() // the dropdown portal lives inside the demo frame
  await relation.getByTestId('keel-filter-add-condition').first().click()
  const value = relation.getByTestId('keel-filter-value').first()
  await value.fill(line)
  await expect(value).toHaveValue(line)
  await builder.getByTestId('keel-filter-apply').click()
  await expect(builder).toHaveCount(0)
}

test('model.relation-filters: the "Related…" condition of the advanced filter', async ({ page }) => {
  const frame = await openFeature(page, 'model.relation-filters', 'admin', MACHINES)
  await expect(frame.getByTestId('keel-row').first()).toBeVisible()
  await relatedLine(frame, 'Line 2')
  const chip = frame.getByTestId('keel-filter-chip')
  await expect(chip).toContainText('Installed in')
  await expect(chip).toContainText('Line 2')
  await expect(frame.getByTestId('keel-row')).toHaveCount(2) // Welder W2, Robot R1
  // By the Code column: the Feeds column of Welder W2 also shows "Robot R1".
  for (const code of ['W2', 'R1']) await expect(frame.getByTestId('keel-row').getByRole('cell', { name: code, exact: true })).toHaveCount(1)
  await frame.getByTestId('keel-filter-chip-clear').click()
  await expect(chip).toHaveCount(0)
})

test('model.relation-filters: a related object the persona cannot read never matches', async ({ page }) => {
  const frame = await openFeature(page, 'model.relation-filters', 'lines', MACHINES)
  await expect(frame.getByTestId('keel-row').first()).toBeVisible()
  await relatedLine(frame, 'Line 2')
  await expect(frame.getByTestId('keel-filter-chip')).toContainText('Line 2')
  await expect(frame.getByTestId('keel-row')).toHaveCount(0)
})

test('model.relation-filters: the natural-language filter follows relations', async ({ page }) => {
  const frame = await openFeature(page, 'model.relation-filters', 'admin', MACHINES)
  const response = page.waitForResponse((r) => r.url().includes('/api/ai/filter/') && r.request().method() === 'POST')
  const input = frame.getByTestId('keel-ai-filter')
  await input.fill('machines installed in Line 1')
  await input.press('Enter')
  expect((await response).status()).toBe(200)
  const builder = frame.getByTestId('keel-filter-builder').getByRole('dialog')
  await expect(builder.getByTestId('keel-filter-relation')).toHaveCount(1)
  await expect(builder.getByTestId('keel-filter-value').first()).toHaveValue('Line 1')
  await builder.getByTestId('keel-filter-apply').click()
  await expect(frame.getByTestId('keel-row')).toHaveCount(3)
})
