import { expect, test } from '@playwright/test'
import { openFeature } from '../helpers'

/**
 * model.relations / ui.graph-explorer: the Relations tab groups an object's neighbors by relation end, the explorer draws and expands
 * the graph, and the LineGuest persona sees only what it may traverse (no Line 2, no feed chain, no manuals). Read-only.
 */
test('model.relations: the Relations tab lists related objects per relation', async ({ page }) => {
  const frame = await openFeature(page, 'model.relations', 'admin', 0)
  await frame.getByRole('tab', { name: 'Relations' }).click()
  const panel = frame.getByTestId('keel-relations')
  await expect(panel).toBeVisible()
  await expect(panel.getByTestId('keel-relation-installedIn')).toContainText('Line 1')
  await expect(panel.getByTestId('keel-relation-feeds')).toContainText('Welder W2')
  await expect(panel.getByTestId('keel-relation-fedBy')).toContainText('Press P1')
  await expect(panel.getByTestId('keel-relation-documentedBy')).toContainText('Welding service guide')
  await expect(panel).not.toContainText('Body Shop') // the cost center: Relation = "" keeps it out of the graph
})

test('model.relations: per-hop security for the LineGuest persona', async ({ page }) => {
  const welder = await openFeature(page, 'model.relations', 'lines', 0)
  await welder.getByRole('tab', { name: 'Relations' }).click()
  const panel = welder.getByTestId('keel-relations')
  await expect(panel.getByTestId('keel-relation-installedIn')).toContainText('Line 1')
  await expect(panel.getByTestId('keel-relation-feeds')).toHaveCount(0)
  await expect(panel.getByTestId('keel-relation-documentedBy')).toHaveCount(0)

  const area = await openFeature(page, 'model.relations', 'lines', 1)
  await area.getByRole('tab', { name: 'Relations' }).click()
  const parts = area.getByTestId('keel-relations').getByTestId('keel-relation-hasPart')
  await expect(parts).toContainText('Line 1')
  await expect(parts).not.toContainText('Line 2')
})

test('ui.graph-explorer: draws the plant, expands a node and lists it for the keyboard', async ({ page }) => {
  const frame = await openFeature(page, 'ui.graph-explorer', 'admin', 0)
  const graph = frame.getByTestId('keel-graph')
  await expect(graph).toBeVisible()
  await expect(graph.getByTestId('keel-graph-node').filter({ hasText: 'Bursa Plant' })).toBeVisible()
  await expect(graph.getByTestId('keel-graph-node').filter({ hasText: 'Line 2' })).toBeVisible()
  const row = graph.getByTestId('keel-graph-row').filter({ hasText: 'Line 1' })
  await row.getByRole('button', { name: 'Expand' }).click()
  await expect(graph.getByTestId('keel-graph-node').filter({ hasText: 'Welder W1' })).toBeVisible()
  await expect(row.getByRole('button', { name: 'Expanded' })).toBeDisabled()

  const guest = await openFeature(page, 'ui.graph-explorer', 'lines', 0)
  await expect(guest.getByTestId('keel-graph-node').filter({ hasText: 'Line 1' })).toBeVisible()
  await expect(guest.getByTestId('keel-graph')).not.toContainText('Line 2')
})
