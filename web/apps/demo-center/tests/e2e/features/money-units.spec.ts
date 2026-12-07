import { expect, test } from '@playwright/test'
import { openFeature, rows } from '../helpers'

/** ui.formats demo 2: Demo.PriceQuote, seeded with one quote per currency (EUR, USD, TRY, JPY). */
const QUOTES = 2

test('ui.formats: each row shows its amount in its own currency, units as stored (English)', async ({ page }) => {
  const frame = await openFeature(page, 'ui.formats', 'admin', QUOTES)
  await expect(rows(frame)).toHaveCount(4)
  const row = (item: string) => rows(frame).filter({ hasText: item })
  await expect(row('Flow meter')).toContainText('$4,300.00')
  await expect(row('Pressure transmitter')).toContainText('€1,250.50')
  await expect(row('Temperature probe')).toContainText('¥182,000')
  await expect(row('Control valve')).toContainText('98,750.75')
  // Metric (the default unit system): the stored units.
  await expect(row('Pressure transmitter')).toContainText('1.8 kg')
  await expect(row('Pressure transmitter')).toContainText('20 °C')
})
