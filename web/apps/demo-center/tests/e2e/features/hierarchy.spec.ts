import { expect, test, type FrameLocator } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * model.hierarchy: the Asset list opens as a lazily expanded tree, the detail view shows the ancestors, the parent picker leaves out
 * the node's own subtree, and the subtree-scoped persona sees the Istanbul plant as the only root (nothing of Izmir, not even in
 * counts or breadcrumbs). Read-only: nothing is saved.
 */
const node = (frame: FrameLocator, name: string) => frame.getByTestId('keel-tree-row').filter({ hasText: name }).first()

async function expand(frame: FrameLocator, name: string) {
  const row = node(frame, name)
  await expect(row).toHaveAttribute('aria-expanded', 'false')
  await row.getByTestId('keel-tree-toggle').click()
  await expect(row).toHaveAttribute('aria-expanded', 'true')
}

test('model.hierarchy: tree list with lazy levels and a flat switch', async ({ page }) => {
  const frame = await openFeature(page, 'model.hierarchy', 'admin', 0)
  const tree = frame.getByTestId('keel-tree')
  await expect(tree).toBeVisible()
  await expect(frame.getByTestId('keel-tree-row')).toHaveCount(2) // the two Acme sites
  await expand(frame, 'Istanbul Plant')
  await expand(frame, 'Assembly')
  await expand(frame, 'Line 1')
  await expect(node(frame, 'Robot 07')).toHaveAttribute('aria-level', '4')
  await expect(node(frame, 'Robot 07').getByTestId('keel-tree-toggle')).toHaveCount(0) // a leaf
  await expect(tree).not.toContainText('Rotterdam') // Globex's tree

  await frame.getByTestId('keel-tree-mode').getByText('List').click()
  await expect(frame.getByTestId('keel-tree')).toHaveCount(0)
  await expect(frame.getByTestId('keel-row')).toHaveCount(12)
  await frame.getByTestId('keel-tree-mode').getByText('Tree').click()
  await expect(frame.getByTestId('keel-tree')).toBeVisible()
})

test('model.hierarchy: breadcrumb of ancestors and a parent picker without the own subtree', async ({ page }) => {
  const robot = await openFeature(page, 'model.hierarchy', 'admin', 1)
  await expect(robot.getByTestId('keel-tree-crumb')).toHaveText(['Istanbul Plant', 'Assembly', 'Line 1'])

  const assembly = await openFeature(page, 'model.hierarchy', 'admin', 2)
  await expect(assembly.getByTestId('keel-tree-crumb')).toHaveText(['Istanbul Plant'])
  const lookup = page.waitForResponse((r) => /\/lookup\?.*excludeSubtree=a55e0000-0000-4000-8000-000000000002/.test(r.url()))
  // The label also names the (rendered) options listbox: target the input itself.
  await assembly.getByLabel('Parent', { exact: true }).and(assembly.locator('input')).click()
  await lookup
  const options = assembly.getByRole('option')
  await expect(options.filter({ hasText: 'Paint Shop' })).toHaveCount(1)
  await expect(options.filter({ hasText: 'Line 1' })).toHaveCount(0)
  await expect(options.filter({ hasText: 'Robot 07' })).toHaveCount(0)
})

test('model.hierarchy: the plant persona sees only its subtree, as a tree of its own', async ({ page }) => {
  const frame = await openFeature(page, 'model.hierarchy', 'plant', 0)
  await expect(frame.getByTestId('keel-tree-row')).toHaveCount(1)
  await expect(node(frame, 'Istanbul Plant')).toBeVisible()
  await expect(frame.getByTestId('keel-tree')).not.toContainText('Izmir')

  const robot = await openFeature(page, 'model.hierarchy', 'plant', 1)
  await expect(robot.getByTestId('keel-tree-crumb')).toHaveText(['Istanbul Plant', 'Assembly', 'Line 1'])

  const globex = await openFeature(page, 'model.hierarchy', 'globex', 0)
  await expect(globex.getByTestId('keel-tree-row')).toHaveCount(1)
  await expect(node(globex, 'Rotterdam Terminal')).toBeVisible()
})
