import { expect, test } from '@playwright/test'
import { login, openEntity, rowCount } from './helpers'

test('/api/meta is revalidated with its ETag (304 after a reload)', async ({ page }) => {
  const first = page.waitForResponse((r) => r.url().endsWith('/api/meta') && r.request().method() === 'GET')
  await login(page, 'admin')
  const initial = await first
  expect(initial.status()).toBe(200)
  const etag = initial.headers()['etag']
  expect(etag).toMatch(/^"[0-9a-f]{32}"$/)

  const second = page.waitForResponse((r) => r.url().endsWith('/api/meta') && r.request().method() === 'GET')
  await page.reload()
  const revalidated = await second
  expect(revalidated.request().headers()['if-none-match']).toBe(etag)
  expect(revalidated.status()).toBe(304)
  // The cached document still renders the model-driven navigation and views.
  await openEntity(page, 'Product')
  await expect(rowCount(page)).toHaveText('40 rows')
})
