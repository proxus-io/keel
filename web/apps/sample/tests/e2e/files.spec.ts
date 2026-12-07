import { deflateSync } from 'node:zlib'
import { expect, test, type Page } from '@playwright/test'
import { API, apiCall, login, openEntity, seriousViolations, shot } from './helpers'

const ALICE = 'a0000000-0000-4000-8000-000000000002'

/** A solid-colour PNG (w × h, RGB) built in memory: a realistic photo stand-in without binary fixtures. */
function png(w: number, h: number, rgb: [number, number, number]): Buffer {
  const crcTable = Array.from({ length: 256 }, (_, n) => {
    let c = n
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1
    return c >>> 0
  })
  const crc = (buf: Buffer) => {
    let c = 0xffffffff
    for (const b of buf) c = crcTable[(c ^ b) & 0xff]! ^ (c >>> 8)
    return (c ^ 0xffffffff) >>> 0
  }
  const chunk = (type: string, data: Buffer) => {
    const len = Buffer.alloc(4)
    len.writeUInt32BE(data.length)
    const body = Buffer.concat([Buffer.from(type, 'ascii'), data])
    const sum = Buffer.alloc(4)
    sum.writeUInt32BE(crc(body))
    return Buffer.concat([len, body, sum])
  }
  const ihdr = Buffer.alloc(13)
  ihdr.writeUInt32BE(w, 0)
  ihdr.writeUInt32BE(h, 4)
  ihdr[8] = 8
  ihdr[9] = 2
  const raw = Buffer.alloc((w * 3 + 1) * h)
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const o = y * (w * 3 + 1) + 1 + x * 3
      const shade = (x + y) % 40 < 20 ? 1 : 0.85
      raw[o] = Math.round(rgb[0] * shade)
      raw[o + 1] = Math.round(rgb[1] * shade)
      raw[o + 2] = Math.round(rgb[2] * shade)
    }
  }
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]), chunk('IHDR', ihdr), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0))])
}

/** GET with the signed-in user's token; returns the status only (the body of a file download is not needed). */
async function status(page: Page, path: string): Promise<number> {
  return page.evaluate(async (url) => {
    const key = Object.keys(sessionStorage).find((k) => k.startsWith('oidc.user:'))!
    const token = (JSON.parse(sessionStorage.getItem(key)!) as { access_token: string }).access_token
    return (await fetch(url, { headers: { Authorization: `Bearer ${token}` } })).status
  }, API + path)
}

test('Product photo: upload with preview, save, reload, thumbnail in the list; another SalesRep gets 404', async ({ browser }) => {
  const admin = await (await browser.newContext()).newPage()
  await login(admin, 'admin')
  const stamp = Date.now()
  const name = `E2E photo ${stamp}`
  const created = await apiCall(admin, 'POST', '/data/Inventory.Product', { Name: name, Sku: `PH-${stamp % 1_000_000}`, Price: 10, Cost: 4, OwnerId: ALICE })
  expect(created.status).toBe(201)
  const id = (created.json as { Id: string }).Id
  try {
    const alice = await (await browser.newContext()).newPage()
    await login(alice, 'alice', `/Inventory.Product/${id}`)
    await expect(alice.getByRole('heading', { level: 1, name })).toBeVisible()
    const field = alice.locator('[data-file-member="PhotoId"]')
    await expect(field).toBeVisible()
    await expect(field.getByLabel('No file')).toBeVisible()

    await alice.locator('input[type=file]').first().setInputFiles({ name: 'drill.png', mimeType: 'image/png', buffer: png(320, 200, [40, 110, 200]) })
    const preview = alice.getByTestId('image-preview')
    await expect(preview).toBeVisible()
    await expect(alice.getByText(/Not saved yet/)).toBeVisible()
    expect(await preview.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBe(320)

    await alice.getByRole('button', { name: 'Save' }).click()
    await expect(alice.getByText(/Not saved yet/)).toHaveCount(0)
    await alice.reload()
    await expect(alice.getByTestId('image-preview')).toBeVisible()
    await expect(alice.getByText(/drill\.png/)).toBeVisible()
    expect(await seriousViolations(alice), 'detail with photo').toEqual([])
    await alice.waitForTimeout(300)
    await shot(alice, 'f1-product-photo-detail.png')

    // The list shows a thumbnail in the Photo column.
    await openEntity(alice, 'Product')
    await alice.getByRole('textbox', { name: 'Search Product' }).fill(name)
    const thumb = alice.getByTestId('keel-row').first().getByRole('img', { name: /Preview of Photo/ })
    await expect(thumb).toBeVisible()
    expect(await seriousViolations(alice), 'list with thumbnails').toEqual([])
    await shot(alice, 'f2-product-list-thumbnail.png')

    // sam (SalesRep) owns other products: alice's product and its photo do not exist for him.
    const sam = await (await browser.newContext()).newPage()
    await login(sam, 'sam')
    expect(await status(sam, `/data/Inventory.Product/${id}/files/PhotoId`)).toBe(404)
    expect(await status(sam, `/data/Inventory.Product/${id}/files/PhotoId?inline=1`)).toBe(404)
    const fileId = ((await apiCall(admin, 'GET', `/data/Inventory.Product/${id}`)).json as { PhotoId: string }).PhotoId
    expect(await status(sam, `/files/${fileId}`)).toBe(404)
  } finally {
    await apiCall(admin, 'DELETE', `/data/Inventory.Product/${id}`)
  }
})

test('Inspection report: any file, downloaded as an attachment; remove clears it', async ({ page }) => {
  await login(page, 'admin')
  const stamp = Date.now()
  const created = await apiCall(page, 'POST', '/data/Inventory.Inspection', { Title: `E2E inspection ${stamp}` })
  expect(created.status).toBe(201)
  const id = (created.json as { Id: string }).Id
  try {
    await page.goto(`/Inventory.Inspection/${id}`)
    await expect(page.getByRole('heading', { level: 1, name: `E2E inspection ${stamp}` })).toBeVisible()
    const field = page.locator('[data-file-member="ReportId"]')
    await page.locator('input[type=file]').first().setInputFiles({
      name: 'Denetim raporu.pdf',
      mimeType: 'application/pdf',
      buffer: Buffer.from('%PDF-1.4\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n'),
    })
    await expect(field.getByRole('button', { name: 'Denetim raporu.pdf' })).toBeVisible()
    await expect(field.getByText(/Not saved yet/)).toBeVisible()
    await page.getByRole('button', { name: 'Save' }).click()
    await expect(field.getByText(/Not saved yet/)).toHaveCount(0)
    await page.reload()
    await expect(field.getByRole('button', { name: 'Denetim raporu.pdf' })).toBeVisible()
    const [download] = await Promise.all([page.waitForEvent('download'), field.getByRole('button', { name: 'Denetim raporu.pdf' }).click()])
    expect(download.suggestedFilename()).toBe('Denetim raporu.pdf')
    expect(await seriousViolations(page), 'inspection with report').toEqual([])
    await shot(page, 'f3-inspection-attachment.png')

    await page.getByRole('button', { name: 'Remove file' }).click()
    await expect(field.getByText('No file')).toBeVisible()
    await page.getByRole('button', { name: 'Save' }).click()
    await expect.poll(async () => ((await apiCall(page, 'GET', `/data/Inventory.Inspection/${id}`)).json as { ReportId: string | null }).ReportId).toBeNull()
  } finally {
    await apiCall(page, 'DELETE', `/data/Inventory.Inspection/${id}`)
  }
})
