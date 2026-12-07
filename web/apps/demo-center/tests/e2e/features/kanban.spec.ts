import { expect, test, type FrameLocator, type Page } from '@playwright/test'
import { openFeature } from '../helpers'

// lists.kanban: boards over a state member (Demo.LeaveRequest, LeaveRequestSeed: six requests in Draft, request 6 has 0 days) and over
// plain enums (Demo.Issue, IssueSeed). Every spec puts the cards back, so the seeded data stays as other runs expect it.

const column = (frame: FrameLocator, name: string) => frame.locator(`[data-testid="keel-kanban-column"][data-column="${name}"]`)
const card = (frame: FrameLocator, title: string) => frame.getByTestId('keel-kanban-card').filter({ hasText: title })

/** Opens the card menu of `title` (once no move of it is pending) and returns its "Move to" item for column `to`. */
async function moveItem(frame: FrameLocator, title: string, to: string) {
  await expect(card(frame, title)).toHaveCount(1)
  await expect(card(frame, title)).not.toHaveAttribute('data-pending', /.*/)
  await card(frame, title).getByTestId('keel-kanban-card-menu').click()
  return frame.getByTestId(`keel-kanban-move-${to}`)
}

/** Moves `title` to `to` with the card menu (the item must be enabled: the card's object has loaded and allows it). */
async function moveTo(frame: FrameLocator, title: string, to: string) {
  const item = await moveItem(frame, title, to)
  await expect(item).toBeEnabled()
  await item.click()
}

/** The column a card is in now (specs never assume seeded positions of rows other specs may change). */
const columnOfCard = async (frame: FrameLocator, title: string) =>
  (await card(frame, title).locator('xpath=ancestor::section[@data-testid="keel-kanban-column"]').getAttribute('data-column')) ?? ''

const actionResponse = (page: Page) => page.waitForResponse((r) => /\/api\/actions\//.test(r.url()) && r.request().method() === 'POST')

test('lists.kanban: clerk submits a leave request by drag and drop, may not approve, and withdraws it from the menu', async ({ page }) => {
  const frame = await openFeature(page, 'lists.kanban', 'clerk', 0)
  const board = frame.getByTestId('keel-kanban')
  await expect(board).toHaveAttribute('data-board', 'Status')
  await expect(board).toHaveAttribute('data-mode', 'transition')
  await expect(frame.getByTestId('keel-kanban-column')).toHaveCount(4)
  await expect(card(frame, 'Summer holiday 1')).toBeVisible()
  await expect(column(frame, 'Draft').getByTestId('keel-kanban-count')).not.toHaveText('')

  // Approve / Reject are denied to the clerk: refused before any request.
  const approve = await moveItem(frame, 'Summer holiday 1', 'Approved')
  await expect(approve).toBeDisabled()
  await page.keyboard.press('Escape')

  // Drag: Draft → Submitted runs the Submit transition.
  const submitted = actionResponse(page)
  await card(frame, 'Summer holiday 1').dragTo(column(frame, 'Submitted'))
  expect((await submitted).url()).toContain('Demo.LeaveRequest.StateMachine.Status.Submit')
  await expect(column(frame, 'Submitted').getByTestId('keel-kanban-card').filter({ hasText: 'Summer holiday 1' })).toBeVisible()

  // Keyboard alternative: the card menu moves it back (Withdraw).
  const withdrawn = actionResponse(page)
  await moveTo(frame, 'Summer holiday 1', 'Draft')
  expect((await withdrawn).url()).toContain('Demo.LeaveRequest.StateMachine.Status.Withdraw')
  await expect(column(frame, 'Draft').getByTestId('keel-kanban-card').filter({ hasText: 'Summer holiday 1' })).toBeVisible()
})

test('lists.kanban: the Submit guard refuses request 6 (0 days) once the card is loaded', async ({ page }) => {
  const frame = await openFeature(page, 'lists.kanban', 'clerk', 0)
  const submit = await moveItem(frame, 'Summer holiday 6', 'Submitted')
  // The menu loads the object: its $actions do not list Submit (Days > 0 guard evaluated by the server).
  await expect(submit).toBeDisabled()
})

test('lists.kanban: manager rejects with a reason; cancelling the dialog puts the card back', async ({ page }) => {
  const frame = await openFeature(page, 'lists.kanban', 'manager', 0)
  const submitted = actionResponse(page)
  await moveTo(frame, 'Summer holiday 2', 'Submitted')
  await submitted

  await moveTo(frame, 'Summer holiday 2', 'Rejected')
  const dialog = frame.getByTestId('keel-kanban-dialog').getByRole('dialog')
  await expect(dialog).toBeVisible()
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(column(frame, 'Submitted').getByTestId('keel-kanban-card').filter({ hasText: 'Summer holiday 2' })).toBeVisible()

  const withdrawn = actionResponse(page)
  await moveTo(frame, 'Summer holiday 2', 'Draft')
  await withdrawn
  await expect(column(frame, 'Draft').getByTestId('keel-kanban-card').filter({ hasText: 'Summer holiday 2' })).toBeVisible()
})

test('lists.kanban: plain enum boards save with If-Match, show WIP limits and roll back server errors', async ({ page }) => {
  const frame = await openFeature(page, 'lists.kanban', 'manager', 1)
  await expect(frame.getByTestId('keel-kanban')).toHaveAttribute('data-mode', 'update')
  await expect(column(frame, 'InProgress').getByTestId('keel-kanban-count')).toHaveText(/^\d+ \/ 3$/)

  // Wherever another spec left it: move the card to another column and back.
  const title = 'Dark mode contrast'
  await expect(card(frame, title)).toHaveCount(1)
  const home = await columnOfCard(frame, title)
  const away = home === 'Resolved' ? 'Closed' : 'Resolved'
  const patched = page.waitForResponse((r) => /\/api\/data\/Demo\.Issue\//.test(r.url()) && r.request().method() === 'PATCH')
  await card(frame, title).dragTo(column(frame, away))
  const response = await patched
  expect(response.request().headers()['if-match']).toBeTruthy()
  expect(response.ok()).toBe(true)
  await expect(column(frame, away).getByTestId('keel-kanban-card').filter({ hasText: title })).toBeVisible()
  await moveTo(frame, title, home)
  await expect(column(frame, home).getByTestId('keel-kanban-card').filter({ hasText: title })).toBeVisible()
  await expect(card(frame, title)).not.toHaveAttribute('data-pending', /.*/)

  // Priority board: an urgent issue needs an assignee (IssueLogic): the server refuses, the card goes back to Normal.
  await frame.getByTestId('keel-board-switch').getByText('Priority board').click()
  await expect(frame.getByTestId('keel-kanban')).toHaveAttribute('data-board', 'ByPriority')
  const unassigned = 'Export ignores the time zone'
  const priority = await columnOfCard(frame, unassigned)
  await moveTo(frame, unassigned, 'Urgent')
  await expect(frame.getByText('An urgent issue needs an assignee.')).toBeVisible()
  await expect(column(frame, priority).getByTestId('keel-kanban-card').filter({ hasText: unassigned })).toBeVisible()

  // Back to the grid: the same list, same filters.
  await frame.getByTestId('keel-board-switch').getByText('Grid').click()
  await expect(frame.getByTestId('keel-grid')).toBeVisible()
})

test('lists.kanban: the clerk cannot move cards on the priority board or move locked issues', async ({ page }) => {
  const frame = await openFeature(page, 'lists.kanban', 'clerk', 2)
  await expect(frame.getByTestId('keel-kanban')).toHaveAttribute('data-mode', 'none')
  await expect(frame.getByTestId('keel-kanban-hint')).toContainText('You cannot move cards')
  await expect(frame.locator('[data-testid="keel-kanban-card"][draggable="true"]')).toHaveCount(0)

  await frame.getByTestId('keel-board-switch').getByText('Status board').click()
  await expect(card(frame, 'Audit export for Q3')).toHaveCount(1)
  const lockedHome = await columnOfCard(frame, 'Audit export for Q3')
  const locked = await moveItem(frame, 'Audit export for Q3', lockedHome === 'Closed' ? 'Open' : 'Closed')
  await expect(locked).toBeDisabled() // object-level write deny ($canWrite false)
})
