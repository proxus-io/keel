import { expect, test } from '@playwright/test'
import { openFeature } from '../helpers'

test('model.semantics: a product as JSON-LD has a tenant IRI, schema.org typing and a linked category', async ({ page }) => {
  const frame = await openFeature(page, 'model.semantics', 'admin')
  const output = frame.getByTestId('semantics-output')
  await expect(frame.getByTestId('semantics-status')).toContainText('200 · application/ld+json')
  await expect(output).toContainText('"@id": "urn:keel:')
  await expect(output).toContainText('Demo.Product/7a200000-0000-4000-8000-000000000001')
  await expect(output).toContainText('https://schema.org/Product')
  await expect(output).toContainText('"prefLabel"')
})

test('model.semantics: Salary is in the admin JSON-LD and @context, never in the viewer one', async ({ page }) => {
  const admin = await openFeature(page, 'model.semantics', 'admin')
  await admin.getByTestId('semantics-entity').getByText('Demo.Employee').click()
  await expect(admin.getByTestId('semantics-output')).toContainText('"Salary"')

  const viewer = await openFeature(page, 'model.semantics', 'viewer')
  await viewer.getByTestId('semantics-entity').getByText('Demo.Employee').click()
  await expect(viewer.getByTestId('semantics-status')).toContainText('200')
  await expect(viewer.getByTestId('semantics-output')).toContainText('Demo.Employee/')
  await expect(viewer.getByTestId('semantics-output')).not.toContainText('Salary')
  await viewer.getByTestId('semantics-view').getByText('@context').click()
  await expect(viewer.getByTestId('semantics-output')).toContainText('"Demo.Employee"')
  await expect(viewer.getByTestId('semantics-output')).not.toContainText('Salary')
})

test('model.semantics: SHACL, SKOS and Turtle exports describe the model', async ({ page }) => {
  const frame = await openFeature(page, 'model.semantics', 'admin')
  const output = frame.getByTestId('semantics-output')
  await frame.getByTestId('semantics-view').getByText('SHACL').click()
  await expect(output).toContainText('sh:NodeShape')
  await frame.getByTestId('semantics-view').getByText('SKOS').click()
  await expect(output).toContainText('skos:ConceptScheme')
  await expect(output).toContainText('skos:exactMatch schema:InStock')
  await frame.getByTestId('semantics-view').getByText('Turtle').click()
  await expect(output).toContainText('qudt:hasUnit unit:DEG_C')
  await expect(output).toContainText('qudt:ucumCode "Cel"')
})
