import { expect, test } from '@playwright/test'
import { openFeature } from '../helpers'

// The browser runs in Istanbul with an en-US tag; the demo's viewer zone differs from it (America/Chicago by default).
test.use({ timezoneId: 'Europe/Istanbul', locale: 'en-US' })

test('ui.formats: one record in de-DE / en-GB / tr-TR formats, in a viewer zone that is not the browser zone', async ({ page }) => {
  const frame = await openFeature(page, 'ui.formats', 'admin')
  await expect(frame.getByTestId('demo-formats-device')).toContainText('Europe/Istanbul')
  await expect(frame.getByTestId('demo-formats-amount-de-DE')).toHaveText('1.234.567,89')
  await expect(frame.getByTestId('demo-formats-amount-en-GB')).toHaveText('1,234,567.89')
  await expect(frame.getByTestId('demo-formats-amount-tr-TR')).toHaveText('1.234.567,89')
  await expect(frame.getByTestId('demo-formats-week-en-US')).toHaveText('Sunday')
  await expect(frame.getByTestId('demo-formats-week-de-DE')).toHaveText('Monday')
  // 2026-03-15T13:30Z is 08:30 CDT in Chicago (not 16:30 as the Istanbul browser would show).
  await expect(frame.getByTestId('demo-formats-at-de-DE')).toContainText('08:30')
  await expect(frame.getByTestId('demo-formats-at-en-GB')).toContainText('08:30')
  await frame.getByTestId('demo-formats-zone').getByText('Asia/Tokyo').click()
  await expect(frame.getByTestId('demo-formats-at-tr-TR')).toContainText('22:30')
  // The picker shows the stored instant in the same viewer zone (2026-03-08T07:30Z = 16:30 in Tokyo), formatted in the viewer's OWN
  // formatting locale (en-US here: 12-hour clock), with a zone suffix because Tokyo is not the browser's zone.
  await expect(frame.getByTestId('demo-formats-picker')).toHaveText('03/08/2026 04:30 PM GMT+9')
  await expect(frame.getByTestId('demo-formats-instant')).toContainText('2026-03-08T07:30:00.000Z')
})

test('ui.formats: text sorts by language (Ç after C in Turkish, umlauts with their base letter in German), or by code point', async ({ page }) => {
  const frame = await openFeature(page, 'ui.formats', 'admin')
  const table = frame.getByTestId('demo-sort-table')
  await expect(table).toBeVisible()
  // Code point order: uppercase A–Z first, accented capitals after Z.
  await expect(frame.getByTestId('demo-sort-codepoint-0')).toHaveText('Apfel')
  await expect(frame.getByTestId('demo-sort-tr-0')).toHaveText('Apfel')
  // Turkish: ı/I before i/İ; German: Ä next to A.
  await expect(frame.getByTestId('demo-sort-de-1')).toHaveText('Äpfel')
})
