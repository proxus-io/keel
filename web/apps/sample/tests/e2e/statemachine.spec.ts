import { expect, test, type Page } from '@playwright/test'
import { apiCall, columnHeader, login, rows, seriousViolations, shot } from './helpers'

/**
 * Purchase order state machine: the status badge and "Change status" menu in the detail view, guards (no lines ⇒ Order not offered;
 * bulk with an empty order ⇒ invalidIds notification), the reason dialog of Cancel, the history entry with the reason, bulk transitions
 * in the list, Sales without Reopen, and the Turkish captions.
 */
const MACHINE = 'Inventory.PurchaseOrder.StateMachine.Status'

async function firstId(page: Page, entity: string): Promise<string> {
  const r = await apiCall(page, 'POST', `/data/${entity}/query`, { take: 1, select: ['Id'] })
  expect(r.status).toBe(200)
  return (r.json as { rows: { Id: string }[] }).rows[0]!.Id
}

/** A Draft purchase order (through the API) with `lines` lines; the server assigns its number ([AutoNumber]). */
async function createOrder(page: Page, lines: number): Promise<{ id: string; number: string }> {
  const supplier = await firstId(page, 'Inventory.Supplier')
  const products = (await apiCall(page, 'POST', '/data/Inventory.Product/query', { take: lines, select: ['Id'] })).json as { rows: { Id: string }[] }
  const r = await apiCall(page, 'POST', '/data/Inventory.PurchaseOrder', {
    SupplierId: supplier,
    Lines: products.rows.slice(0, lines).map((p) => ({ ProductId: p.Id, Quantity: 2, UnitPrice: 5 })),
  })
  expect(r.status, JSON.stringify(r.json)).toBe(201)
  const created = r.json as { Id: string; Number: string }
  return { id: created.Id, number: created.Number }
}

const badge = (page: Page) => page.getByTestId('keel-state-badge')
const menu = (page: Page) => page.getByTestId('keel-state-menu-Status')

test.describe('state machine', () => {
  test('detail: badge, transitions with guard and reason, history, no Reopen for Sales', async ({ page }) => {
    await login(page, 'alice')
    const { id } = await createOrder(page, 1)
    const { id: empty } = await createOrder(page, 0)

    // Guard: an order without lines cannot be placed (the server leaves Order out of $actions).
    await page.goto(`/Inventory.PurchaseOrder/${empty}`)
    await expect(badge(page)).toHaveAttribute('data-state', 'Draft')
    await menu(page).click()
    await expect(page.getByTestId('keel-transition-Order')).toBeDisabled()
    await expect(page.getByTestId('keel-transition-Order')).toHaveAttribute('title', 'Not available in the current status')
    await expect(page.getByTestId('keel-transition-Reopen')).toHaveCount(0) // Sales: DenyAction
    await page.keyboard.press('Escape')

    await page.goto(`/Inventory.PurchaseOrder/${id}`)
    await expect(badge(page)).toHaveText('Draft')
    // The status field is read-only (owned by the machine) and transitions are not toolbar buttons.
    await expect(page.getByTestId(`keel-action-Order`)).toHaveCount(0)
    await menu(page).click()
    await expect(page.getByTestId('keel-transition-Receive')).toBeDisabled()
    await expect(page.getByTestId('keel-transition-Order')).toBeEnabled()
    await shot(page, 'sm1-detail-menu.png')
    await page.keyboard.press('Escape')
    await expect(page.getByRole('menu')).toHaveCount(0)
    expect(await seriousViolations(page), 'detail with state badge').toEqual([])
    await menu(page).click()
    await page.getByTestId('keel-transition-Order').click()
    await expect(badge(page)).toHaveAttribute('data-state', 'Ordered')
    await expect(badge(page)).toHaveText('Ordered')
    await shot(page, 'sm2-detail-ordered.png')

    // Cancel needs a reason: the dialog refuses an empty one.
    await expect(page.locator('.mantine-Notification-root')).toHaveCount(0, { timeout: 10_000 })
    await menu(page).click()
    await page.getByTestId('keel-transition-Cancel').click()
    const dialog = page.getByTestId('keel-transition-dialog')
    await expect(dialog.getByText('Cancel this order?')).toBeVisible()
    await page.getByTestId('keel-transition-confirm').click()
    await expect(dialog.getByText('Enter a reason.')).toBeVisible()
    await page.getByTestId('keel-transition-reason').fill('Supplier withdrew — fiyat değişti')
    await expect(page.getByRole('menu')).toHaveCount(0)
    await page.waitForTimeout(400) // modal transition (axe reads mid-fade colors)
    await shot(page, 'sm3-reason-dialog.png')
    expect(await seriousViolations(page), 'reason dialog').toEqual([])
    await page.getByTestId('keel-transition-confirm').click()
    await expect(badge(page)).toHaveAttribute('data-state', 'Cancelled')

    // History: the transition (by caption) with its reason, plus the status change.
    await page.getByTestId('keel-tab-History').click()
    const entry = page.getByTestId('keel-history-entry').filter({ hasText: 'Action: Cancel' })
    await expect(entry).toBeVisible()
    await expect(entry.getByTestId('keel-history-reason')).toHaveText('Reason: Supplier withdrew — fiyat değişti')
    await shot(page, 'sm4-history.png')

    // Sales may not reopen; the API agrees with the menu.
    const reopen = await apiCall(page, 'POST', `/actions/${MACHINE}.Reopen`, { ids: [id] })
    expect(reopen.status).toBe(403)
    // Nor can anyone set the status directly.
    const patch = await apiCall(page, 'PATCH', `/data/Inventory.PurchaseOrder/${id}`, { Status: 'Draft' })
    expect(patch.status).toBe(403)
    expect((patch.json as { code: string }).code).toBe('keel.forbidden.stateMember')
  })

  test('list: status badges and bulk transition, guard failure reported per selection', async ({ page }) => {
    await login(page, 'alice')
    const [one, two, three] = [(await createOrder(page, 1)).number, (await createOrder(page, 2)).number, (await createOrder(page, 0)).number]
    await page.goto('/Inventory.PurchaseOrder')
    // The numbers are server-assigned and consecutive (one worker): sorted by Number descending, the three new orders lead the list.
    const header = columnHeader(page, 'Number')
    await header.getByRole('button', { name: 'Number', exact: true }).click()
    await header.getByRole('button', { name: 'Number', exact: true }).click()
    await expect(header).toHaveAttribute('aria-sort', 'descending')
    const ours = rows(page).filter({ hasText: new RegExp(`${one}|${two}|${three}`) })
    await expect(ours).toHaveCount(3)
    await expect(ours.getByTestId('keel-state-badge')).toHaveCount(3)
    expect(await seriousViolations(page), 'list with state badges').toEqual([])

    // All three (one without lines): the whole bulk fails and names the failing count; nothing changes.
    for (const n of [one, two, three]) await rows(page).filter({ hasText: n! }).getByRole('checkbox').click()
    await menu(page).click()
    await page.getByTestId('keel-transition-Order').click()
    await expect(page.getByText(/1 selected object not applicable/)).toBeVisible()
    await shot(page, 'sm5-guard-failure.png')
    await expect(ours.locator('[data-state="Draft"]')).toHaveCount(3)

    // The two with lines: one bulk transition.
    await rows(page).filter({ hasText: three! }).getByRole('checkbox').click() // deselect the order without lines
    await menu(page).click()
    await page.getByTestId('keel-transition-Order').click()
    await expect(ours.locator('[data-state="Ordered"]')).toHaveCount(2)
    await expect(ours.locator('[data-state="Draft"]')).toHaveCount(1)
    await expect(rows(page).getByRole('checkbox', { checked: true })).toHaveCount(0) // selection cleared after the bulk
    await expect(page.locator('.mantine-Notification-root').filter({ hasText: 'failed' })).toHaveCount(0, { timeout: 10_000 })
    await page.waitForTimeout(300) // checkbox icon fade-out
    await shot(page, 'sm6-list-bulk.png')
  })

  test('Turkish: state and transition captions', async ({ page }) => {
    await login(page, 'admin')
    const { id } = await createOrder(page, 1)
    await page.getByTestId('keel-locale-menu').click()
    await page.getByRole('menuitem', { name: 'Türkçe' }).click()
    await page.goto(`/Inventory.PurchaseOrder/${id}`)
    await expect(badge(page)).toHaveText('Taslak')
    await expect(menu(page)).toHaveText('Durumu değiştir')
    await menu(page).click()
    await expect(page.getByTestId('keel-transition-Order')).toHaveText('Sipariş ver')
    await expect(page.getByTestId('keel-transition-Reopen')).toHaveText('Yeniden aç') // administrators may reopen
    await shot(page, 'sm7-detail-tr.png')
    await page.getByTestId('keel-transition-Cancel').click()
    await expect(page.getByTestId('keel-transition-dialog').getByText('Bu sipariş iptal edilsin mi?')).toBeVisible()
    await page.getByTestId('keel-transition-confirm').click()
    await expect(page.getByText('Bir gerekçe girin.')).toBeVisible()
    await page.getByRole('button', { name: 'Vazgeç', exact: true }).click()
    await page.getByTestId('keel-locale-menu').click()
    await page.getByRole('menuitem', { name: 'English' }).click()
  })
})
