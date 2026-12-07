import { describe, expect, it } from 'vitest'
import { KeelApiError, KeelClient } from '../src/api/client'
import type { EntityMeta } from '../src/api/types'
import { listColumns } from '../src/model'
import { canExport, exportErrorMessage, exportRequest } from '../src/views/list/exportRequest'
import { product, sensorReading } from './fixtures'

const entity: EntityMeta = {
  ...product,
  operations: { ...product.operations, export: true },
  members: product.members.map((m) => (m.name === 'Sku' ? { ...m, sensitive: true } : m)),
  listView: { ...product.listView, columns: [...product.listView.columns, 'Margin'] },
}

describe('export', () => {
  it('exports the visible stored, non-sensitive columns with the current filter and sort', () => {
    const columns = listColumns(entity)
    const filter = { field: 'Name', op: 'contains', value: 'drill' } as const
    const request = exportRequest(columns, { Price: false }, filter, [{ field: 'Name', desc: true }])!
    expect(request.select).not.toContain('Price') // hidden column
    expect(request.select).not.toContain('Sku') // [Sensitive]
    expect(request.select).not.toContain('Margin') // calculated
    expect(request.select).toContain('Name')
    expect(request.select).toContain('Category.Name')
    expect(request.filter).toEqual(filter)
    expect(request.sort).toEqual([{ field: 'Name', desc: true }])
    expect(exportRequest(columns, Object.fromEntries(columns.map((c) => [c.id, false])), null, [])).toBeNull()
    expect('filter' in exportRequest(columns, {}, null, [])!).toBe(false)
  })

  it('is offered only for regular entities whose meta grants it', () => {
    expect(canExport(entity)).toBe(true)
    expect(canExport(product)).toBe(false)
    expect(canExport({ ...sensorReading, operations: { ...sensorReading.operations, export: true } })).toBe(false)
  })

  it('explains the row limit', () => {
    const limit = new KeelApiError(400, { status: 400, code: 'export.tooManyRows', maxRows: 50000, detail: 'The export is limited to 50000 rows; narrow the filter.' }, '400')
    expect(exportErrorMessage(limit)).toBe(`Too many rows to export (limit ${(50000).toLocaleString()}). Narrow the filter and try again.`)
    expect(exportErrorMessage(new KeelApiError(403, { status: 403, detail: "Exporting 'Product' is not allowed." }, '403'))).toBe("Exporting 'Product' is not allowed.")
  })

  it('posts the request and returns the file with the server file name', async () => {
    const calls: { url: string; init: RequestInit }[] = []
    const fetch = (async (url: string, init: RequestInit) => {
      calls.push({ url, init })
      return new Response('﻿Name\r\nDrill\r\n', {
        status: 200,
        headers: { 'Content-Type': 'text/csv; charset=utf-8', 'Content-Disposition': `attachment; filename="Product-20261205.csv"; filename*=UTF-8''Product-20261205.csv` },
      })
    }) as unknown as typeof globalThis.fetch
    const client = new KeelClient({ baseUrl: 'http://api', fetch })
    const { blob, fileName } = await client.exportRows('Inventory.Product', 'csv', { select: ['Name'] }, { timeZone: 'Europe/Istanbul', delimiter: 'semicolon' })
    expect(fileName).toBe('Product-20261205.csv')
    expect(await blob.text()).toContain('Drill')
    expect(calls[0]!.url).toBe('http://api/data/Inventory.Product/export?format=csv&tz=Europe%2FIstanbul&delimiter=semicolon')
    expect(calls[0]!.init.method).toBe('POST')
    expect(JSON.parse(String(calls[0]!.init.body))).toEqual({ select: ['Name'] })
  })
})
