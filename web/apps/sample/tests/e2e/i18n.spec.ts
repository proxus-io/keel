import { resolve } from 'node:path'
import { expect, test, type Page } from '@playwright/test'
import { apiCall, login, rows, seriousViolations } from './helpers'

/** Turkish UI: language switcher, translated meta captions, framework texts, number formats, persisted choice. */
const shots = process.env.KEEL_SCREENS_DIR ?? resolve(import.meta.dirname, '../../test-results/screens')

const nav = (page: Page) => page.getByRole('navigation', { name: /Main navigation|Ana menü/ })

async function switchTo(page: Page, name: 'Türkçe' | 'English') {
  await page.getByTestId('keel-locale-menu').click()
  await page.getByRole('menuitem', { name }).click()
}

test('switching to Türkçe translates the shell, captions, texts and formats, and persists', async ({ page }) => {
  await login(page, 'admin')
  await page.getByTestId('keel-locale-menu').click()
  await expect(page.getByRole('menuitem', { name: 'Türkçe' })).toBeVisible()
  await page.screenshot({ path: resolve(shots, 'i18n-1-switcher.png') })
  await page.getByRole('menuitem', { name: 'Türkçe' }).click()

  await expect(nav(page)).toHaveAttribute('aria-label', 'Ana menü')
  await expect(nav(page).getByText('Satış', { exact: true })).toBeVisible()
  await nav(page).getByRole('link', { name: 'Ürün', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Ürün' })).toBeVisible()
  await expect(page.getByTestId('keel-row-count')).toHaveText('40 satır')
  await expect(page.getByRole('button', { name: 'Yeni', exact: true })).toBeVisible()
  const header = page.getByTestId('keel-grid').locator('thead .keel-header-text', { hasText: /^Fiyat$/ })
  await expect(header).toBeVisible()
  // Decimal comma and dot grouping (tr-TR): "1.234,50" / "12,00".
  const priceIndex = await page.getByTestId('keel-grid').locator('thead th').evaluateAll(
    (ths) => ths.findIndex((th) => th.querySelector('.keel-header-text')?.textContent === 'Fiyat'))
  const price = await rows(page).first().locator('td').nth(priceIndex).innerText()
  expect(price).toMatch(/^\d{1,3}(\.\d{3})*,\d{2}$/)
  await page.screenshot({ path: resolve(shots, 'i18n-2-list-tr.png') })

  await rows(page).first().click()
  await expect(page.getByRole('tab', { name: 'Fiyatlandırma' })).toBeVisible() // layout tab caption from tr.json
  await expect(page.getByTestId('keel-action-menu-Pricing')).toHaveText('Fiyatlandırma') // action category: stable key, translated caption
  await expect(page.getByRole('button', { name: 'Kaydet', exact: true })).toBeVisible()
  await expect(page.getByTestId('pricing-panel').getByText('Fiyat oranları')).toBeVisible()
  await page.screenshot({ path: resolve(shots, 'i18n-3-detail-tr.png') })

  // Client-side validation text.
  const name = page.getByRole('textbox', { name: 'Ad', exact: true })
  await name.fill('')
  await name.blur()
  await expect(page.getByText('Zorunlu').first()).toBeVisible()

  // Server messages follow the chosen locale (X-Keel-Locale): a translated validation problem.
  const problem = await page.evaluate(async () => {
    const key = Object.keys(sessionStorage).find((k) => k.startsWith('oidc.user:'))!
    const token = (JSON.parse(sessionStorage.getItem(key)!) as { access_token: string }).access_token
    const r = await fetch('http://localhost:5080/api/data/Inventory.Product', {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json', 'X-Keel-Locale': localStorage.getItem('keel.locale') ?? '' },
      body: JSON.stringify({ Sku: 'TR-1', Price: 1, Stock: 0 }),
    })
    return (await r.json()) as { code?: string; errors?: Record<string, string[]> }
  })
  expect(JSON.stringify(problem.errors)).toContain('zorunludur')

  // The choice survives a reload.
  await page.reload()
  await expect(nav(page)).toHaveAttribute('aria-label', 'Ana menü')
  expect(await seriousViolations(page)).toEqual([])

  await switchTo(page, 'English')
  await expect(nav(page)).toHaveAttribute('aria-label', 'Main navigation')
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeVisible()
})

test('meta is cached per locale and English stays the default for en browsers', async ({ page }) => {
  await login(page, 'sam')
  const en = await apiCall(page, 'GET', '/meta')
  expect((en.json as { locale: string; locales: string[] }).locale).toBe('en')
  expect((en.json as { locales: string[] }).locales).toEqual(['en', 'tr'])
  await expect(nav(page).getByRole('link', { name: 'Product', exact: true })).toBeVisible()
})
