import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

// Demo Issue 1 ("Login page times out") and the locked issue 5. Every spec removes what it uploads, so the seeded data stays as other runs
// expect it.

const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64')

const openTab = async (frame: FrameLocator) => {
  await frame.getByRole('tab', { name: 'Attachments' }).click()
  await expect(frame.getByTestId('keel-attachments')).toBeVisible()
}

const row = (frame: FrameLocator, name: string) => frame.getByTestId('keel-attachment-row').filter({ hasText: name })

/** Removes `name` with the confirmation (the test id sits on the Modal root, a zero-size wrapper; its dialog is what becomes visible). */
async function remove(frame: FrameLocator, name: string) {
  await row(frame, name).getByTestId('keel-attachment-delete').click()
  const confirm = frame.getByTestId('keel-attachment-delete-confirm').getByRole('dialog')
  await expect(confirm).toContainText(name)
  await frame.getByTestId('keel-attachment-delete-ok').click()
  await expect(row(frame, name)).toHaveCount(0)
}

test('integration.attachments: admin uploads several files, previews an image and text, removes them (history records both)', async ({ page }) => {
  const frame = await openFeature(page, 'integration.attachments', 'admin')
  await openTab(frame)
  const stamp = Date.now()
  const image = `e2e-${stamp}.png`
  const text = `e2e-${stamp}.txt`
  await frame.getByTestId('keel-attachments-input').setInputFiles([
    { name: image, mimeType: 'image/png', buffer: PNG },
    { name: text, mimeType: 'text/plain', buffer: Buffer.from('hello <b>attachments</b>') },
  ])
  await expect(row(frame, image)).toBeVisible()
  await expect(row(frame, text)).toBeVisible()
  await expect(frame.getByTestId('keel-attachment-upload')).toHaveCount(0)

  await row(frame, image).getByTestId('keel-attachment-preview-button').click()
  const preview = frame.getByTestId('keel-attachment-preview').getByRole('dialog')
  await expect(preview.getByTestId('keel-attachment-preview-image')).toBeVisible()
  await preview.getByRole('button', { name: 'Close' }).click()
  await expect(preview).toBeHidden()

  // Text is shown as text: the markup stays literal.
  await row(frame, text).getByTestId('keel-attachment-preview-button').click()
  await expect(preview.getByTestId('keel-attachment-preview-text')).toHaveText('hello <b>attachments</b>')
  await preview.getByRole('button', { name: 'Close' }).click()
  await expect(preview).toBeHidden()

  await remove(frame, image)
  await remove(frame, text)

  await frame.getByRole('tab', { name: 'History' }).click()
  await expect(frame.getByTestId('keel-history-entry').filter({ hasText: image })).toHaveCount(2)
})

test('integration.attachments: a file whose bytes are not the claimed type is refused', async ({ page }) => {
  const frame = await openFeature(page, 'integration.attachments', 'admin')
  await openTab(frame)
  const before = await frame.getByTestId('keel-attachment-row').count()
  await frame.getByTestId('keel-attachments-input').setInputFiles([
    { name: `fake-${Date.now()}.png`, mimeType: 'image/png', buffer: Buffer.from('MZ\x90\x00 not an image') },
  ])
  await expect(frame.locator('.mantine-Notification-root').filter({ hasText: 'Could not attach' })).toBeVisible()
  await expect(frame.getByTestId('keel-attachment-row')).toHaveCount(before)
})

test('integration.attachments: clerk cannot change a locked issue, viewer has no Attachments tab', async ({ page }) => {
  const clerk = await openFeature(page, 'integration.attachments', 'clerk', 1)
  await openTab(clerk)
  await expect(clerk.getByTestId('keel-attachments-readonly')).toBeVisible()
  await expect(clerk.getByTestId('keel-attachments-dropzone')).toHaveCount(0)

  const viewer = await openFeature(page, 'integration.attachments', 'viewer')
  await expect(viewer.getByRole('tab', { name: 'History' })).toBeVisible()
  await expect(viewer.getByRole('tab', { name: 'Attachments' })).toHaveCount(0)
})
