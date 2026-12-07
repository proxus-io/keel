import { expect, test, type FrameLocator, type Page } from '@playwright/test'
import { openFeature, rows } from '../helpers'

const calibrated = (frame: FrameLocator) => frame.getByRole('radiogroup', { name: /^(Calibrated|Kalibre edildi)$/ })
/** Clicks Save and waits for the PATCH to finish (reopening the page earlier would race the request). */
const save = async (page: Page, frame: FrameLocator) => {
  const patched = page.waitForResponse((r) => r.request().method() === 'PATCH' && r.url().includes('/api/data/Demo.Instrument/'))
  await frame.getByRole('button', { name: /^(Save|Kaydet)$/ }).click()
  expect((await patched).ok()).toBe(true)
}

/**
 * ui.editors: a nullable bool keeps null apart from No (Yes → save → (empty) → save); rerunnable, the seeded value returns to null.
 * Demo 0 is instrument FT-303, seeded with Calibrated = null; the test leaves it null again.
 */
test('ui.editors: nullable boolean is Yes / No / (empty) and null survives a save', async ({ page }) => {
  let frame = await openFeature(page, 'ui.editors', 'admin', 0)
  // Rerunnable from any state: pick the answer that is not stored yet, then go back to (empty).
  const pick = (await calibrated(frame).getByRole('radio', { name: 'Yes' }).isChecked()) ? 'No' : 'Yes'
  await calibrated(frame).getByText(pick, { exact: true }).click()
  await save(page, frame)
  frame = await openFeature(page, 'ui.editors', 'admin', 0)
  await expect(calibrated(frame).getByRole('radio', { name: pick })).toBeChecked()

  await calibrated(frame).getByText('(empty)', { exact: true }).click()
  await save(page, frame)
  frame = await openFeature(page, 'ui.editors', 'admin', 0)
  await expect(calibrated(frame).getByRole('radio', { name: '(empty)' })).toBeChecked()
  await expect(calibrated(frame).getByRole('radio', { name: 'Yes' })).not.toBeChecked()
  await expect(calibrated(frame).getByRole('radio', { name: 'No' })).not.toBeChecked()
})

test('ui.editors: number formats, units, spin buttons and enum variants (English)', async ({ page }) => {
  const frame = await openFeature(page, 'ui.editors', 'admin', 0)
  await expect(frame.getByLabel(/^Load/)).toHaveValue('12.25%')
  await expect(frame.getByLabel(/^Price/)).toHaveValue('€4,300.00')
  await expect(frame.getByLabel(/^Max Temperature/i)).toHaveValue('80 °C')
  const pressure = frame.getByLabel(/^Max Pressure/i)
  await expect(pressure).toHaveValue('40 bar')
  await pressure.press('ArrowUp')
  await expect(pressure).toHaveValue('41 bar')
  await expect(frame.locator('[data-editor="segmented"]').filter({ has: frame.getByRole('radio', { name: 'Large' }) })).toBeVisible()
  await expect(frame.locator('[data-editor="radio"]').getByRole('radio', { name: '(empty)' })).toBeChecked()
  await expect(frame.locator('[data-editor="color"]')).toBeVisible()
  await expect(frame.locator('[data-editor="rating"]')).toBeVisible()
  await expect(frame.locator('[data-editor="password"]')).toHaveAttribute('type', 'password')
  await expect(frame.getByLabel(/^Installed On/i)).toHaveValue(/^\d{2}\/\d{2}\/\d{4}$/)
})

test('ui.editors: Turkish locale formats dates, percent and currency (ayse)', async ({ page }) => {
  const frame = await openFeature(page, 'ui.editors', 'ayse', 0)
  await expect(frame.getByLabel(/^Kurulum tarihi/)).toHaveValue(/^\d{2}\.\d{2}\.\d{4}$/)
  await expect(frame.getByLabel(/^Yük/)).toHaveValue('%12,25')
  await expect(frame.getByLabel(/^Fiyat/)).toHaveValue('€4.300,00')
  // SegmentedControl radios are visually hidden inputs: assert the state, and the visible option text.
  await expect(calibrated(frame).getByRole('radio', { name: '(boş)' })).toBeChecked()
  await expect(calibrated(frame).getByText('(boş)', { exact: true })).toBeVisible()
})

test('ui.editors: list cells show formats and units; (empty) filters nullable booleans', async ({ page }) => {
  const frame = await openFeature(page, 'ui.editors', 'admin', 1)
  await expect(rows(frame)).toHaveCount(4)
  await expect(frame.getByRole('gridcell', { name: '12.25%' }).or(frame.getByText('12.25%'))).toBeVisible()
  await expect(frame.getByText('120.5 °C')).toBeVisible()
  await frame.getByRole('button', { name: /^Filter Calibrated$/ }).click()
  await frame.getByText('(empty)', { exact: true }).click()
  await frame.getByRole('button', { name: /^Apply$/ }).click()
  await expect(rows(frame)).toHaveCount(1)
})

test('ui.editors: the viewer sees every editor read-only', async ({ page }) => {
  const frame = await openFeature(page, 'ui.editors', 'viewer', 0)
  await expect(frame.getByLabel(/^Price/)).toHaveAttribute('readonly', '')
  await expect(frame.getByRole('button', { name: /^Save$/ })).toHaveCount(0)
})
