import { expect, test } from '@playwright/test'
import { openFeature } from '../helpers'

test('ui.themes: presets switch live; the choice is per user and device', async ({ page }) => {
  const frame = await openFeature(page, 'ui.themes', 'admin')
  await expect(frame.getByTestId('demo-theme-preview-industrial-dark')).toBeVisible()
  await frame.getByTestId('demo-theme-presets').getByText('Industrial dark').click()
  await expect(frame.locator('html')).toHaveAttribute('data-mantine-color-scheme', 'dark')
  await expect(frame.getByTestId('demo-theme-preview-industrial-dark')).toContainText('(active)')
  await frame.getByTestId('demo-theme-presets').getByText('Default').click()
  await expect(frame.getByTestId('demo-theme-preview-default')).toContainText('(active)')
})

test('ui.themes: the Fluent preset restyles the whole frame and leaves nothing behind when switched off', async ({ page }) => {
  const frame = await openFeature(page, 'ui.themes', 'admin')
  await expect(frame.getByTestId('demo-theme-preview-fluent')).toBeVisible()
  await frame.getByTestId('demo-theme-presets').getByText('Fluent').click()
  const html = frame.locator('html')
  await expect(html).toHaveAttribute('data-keel-theme', 'fluent')
  await expect(frame.locator('style[data-keel-preset-styles="fluent"]')).toHaveCount(1)
  // Fluent's medium control size and Body1 type ramp, whatever size the view asks for.
  const segment = frame.getByTestId('demo-theme-presets').getByText('Fluent')
  await expect(segment).toHaveCSS('font-size', '14px')
  await expect(frame.getByTestId('demo-theme-preview-fluent')).toContainText('(active)')
  await frame.getByTestId('demo-theme-scheme').getByText('dark').click()
  await expect(html).toHaveAttribute('data-mantine-color-scheme', 'dark')
  await expect(frame.locator('body')).toHaveCSS('background-color', 'rgb(41, 41, 41)')
  await frame.getByTestId('demo-theme-scheme').getByText('light').click()
  await expect(html).toHaveAttribute('data-mantine-color-scheme', 'light')
  await frame.getByTestId('demo-theme-presets').getByText('Default').click()
  await expect(html).toHaveAttribute('data-keel-theme', 'default')
  // The preview of Fluent below still needs the stylesheet; it is scoped to that preview box only.
  await expect(frame.getByTestId('demo-theme-preview-fluent').locator('[data-keel-theme="fluent"]')).toHaveCount(1)
  await expect(frame.locator('body')).toHaveCSS('background-color', 'rgb(255, 255, 255)')
})

test('ui.themes: admin edits Acme branding, Globex keeps its own; reset restores the defaults', async ({ page }) => {
  const admin = await openFeature(page, 'ui.themes', 'admin', 1)
  await expect(admin.getByTestId('keel-branding-page')).toBeVisible()
  await admin.getByTestId('keel-branding-appName').fill('Acme Operations')
  await admin.getByTestId('keel-branding-primaryColor').fill('#2b8a3e')
  await expect(admin.getByTestId('keel-theme-preview')).toContainText('Acme Operations')
  await admin.getByTestId('keel-branding-save').click()
  await expect(admin.getByText('Branding saved.')).toBeVisible()

  // A bad color is rejected before saving (the server validates again).
  await admin.getByTestId('keel-branding-primaryColor').fill('red; background: url(x)')
  await expect(admin.getByText('Enter a color as #rrggbb.')).toBeVisible()
  await expect(admin.getByTestId('keel-branding-save')).toBeDisabled()

  // Globex (another tenant) sees its seeded branding, read-only for its non-admin user, never Acme's.
  const globex = await openFeature(page, 'ui.themes', 'globex', 1)
  await expect(globex.getByTestId('keel-branding-appName')).toHaveValue('Globex Control')
  await expect(globex.getByText('Acme Operations')).toHaveCount(0)

  const again = await openFeature(page, 'ui.themes', 'admin', 1)
  await again.getByTestId('keel-branding-reset').click()
  await again.getByTestId('keel-branding-reset-confirm').click()
  await expect(again.getByTestId('keel-branding-appName')).toHaveValue('')
})
