import { readFileSync } from 'node:fs'
import { expect, test } from '@playwright/test'
import { login, openEntity, rowCount, shot } from './helpers'

test('Export menu downloads CSV and XLSX of the current list view', async ({ page }) => {
  await login(page, 'admin')
  await openEntity(page, 'Product')
  await expect(rowCount(page)).toHaveText('40 rows')
  await page.getByRole('textbox', { name: 'Search Product' }).fill('Garden')
  await expect(rowCount(page)).not.toHaveText('40 rows')
  const visible = Number((await rowCount(page).textContent())!.replace(/[^0-9]/g, ''))

  await page.getByTestId('keel-export').click()
  await expect(page.getByTestId('keel-export-csv')).toBeVisible()
  await page.waitForTimeout(400) // menu open transition, for the screenshot
  await shot(page, 'e1-export-menu.png')
  const [csv] = await Promise.all([page.waitForEvent('download'), page.getByTestId('keel-export-csv').click()])
  expect(csv.suggestedFilename()).toMatch(/^Product-\d{8}-\d{4}\.csv$/)
  const text = readFileSync((await csv.path())!, 'utf8')
  const lines = text.replace(/^﻿/, '').split('\r\n').filter((l) => l.length > 0)
  expect(lines[0]).toContain('Name')
  expect(lines[0]).not.toContain('Supplier') // [Sensitive] members are never exported
  expect(lines.length - 1).toBe(visible) // the list's search applies
  expect(lines.slice(1).every((l) => l.includes('Garden'))).toBe(true)

  await page.getByTestId('keel-export').click()
  const [xlsx] = await Promise.all([page.waitForEvent('download'), page.getByTestId('keel-export-xlsx').click()])
  expect(xlsx.suggestedFilename()).toMatch(/\.xlsx$/)
  expect(readFileSync((await xlsx.path())!).subarray(0, 2).toString()).toBe('PK')
})

test('Viewer has no Export button (DenyExport)', async ({ page }) => {
  await login(page, 'victor')
  await openEntity(page, 'Product')
  await expect(rowCount(page)).toHaveText('40 rows')
  await expect(page.getByTestId('keel-export')).toHaveCount(0)
  await openEntity(page, 'Customer')
  await expect(page.getByTestId('keel-export')).toBeVisible()
})
