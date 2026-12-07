import { expect, test } from '@playwright/test'
import { openFeature } from '../helpers'

test('integration.mcp: admin gets every tool, including the write tools of the Development host', async ({ page }) => {
  const frame = await openFeature(page, 'integration.mcp', 'admin')
  await expect(frame.getByTestId('mcp-inspector')).toBeVisible()
  await expect(frame.getByTestId('mcp-server')).toContainText('protocol 2025-06-18')
  for (const tool of ['keel_describe', 'keel_query', 'keel_aggregate', 'keel_get', 'keel_create', 'keel_update', 'keel_delete', 'keel_run_action'])
    await expect(frame.getByTestId(`mcp-tool-${tool}`)).toBeVisible()
  await expect(frame.getByTestId('mcp-tool-keel_delete')).toContainText('destructive')
  await expect(frame.getByTestId('mcp-connect')).toContainText('claude mcp add --transport http keel')
})

test('integration.mcp: the viewer only gets read tools and never sees Salary', async ({ page }) => {
  const frame = await openFeature(page, 'integration.mcp', 'viewer')
  await expect(frame.getByTestId('mcp-tool-keel_query')).toBeVisible()
  await expect(frame.getByTestId('mcp-tool-keel_create')).toHaveCount(0)
  await expect(frame.getByTestId('mcp-tool-keel_delete')).toHaveCount(0)
  await frame.getByTestId('mcp-entity').click()
  await frame.getByRole('option', { name: 'Demo.Employee', exact: true }).click()
  await frame.getByTestId('mcp-describe').click()
  await expect(frame.getByTestId('mcp-result-status')).toContainText('isError: false')
  await expect(frame.getByTestId('mcp-result')).toContainText('"FullName"')
  await expect(frame.getByTestId('mcp-result')).not.toContainText('Salary')
})

test('integration.mcp: keel_query returns the persona rows as untrusted data; admin sees Salary', async ({ page }) => {
  const frame = await openFeature(page, 'integration.mcp', 'admin')
  await frame.getByTestId('mcp-entity').click()
  await frame.getByRole('option', { name: 'Demo.Employee', exact: true }).click()
  await frame.getByTestId('mcp-describe').click()
  await expect(frame.getByTestId('mcp-result')).toContainText('Salary')
  await frame.getByTestId('mcp-query').click()
  await expect(frame.getByTestId('mcp-result')).toContainText('"untrusted": true')
  await expect(frame.getByTestId('mcp-result')).toContainText('"rows"')
})
