import { describe, expect, it } from 'vitest'
import { KeelApiError, KeelClient } from '../src/api/client'
import type { ImportInspection, ImportStreamEvent } from '../src/api/importTypes'
import { readOnlyMeta } from '../src/api/viewAs'
import type { MetaDocument } from '../src/api/types'
import { canImport } from '../src/views/import/ImportButton'
import {
  allOrNothingBlocked,
  applyChoice,
  applyMatch,
  canCommit,
  canPreview,
  cellErrors,
  initialMapping,
  isStale,
  mappingRequest,
  matchColumn,
  problemMessage,
  progressPercent,
  requiredMissing,
  rowErrors,
  writableRows,
} from '../src/views/import/importModel'
import { foldEvent, type ImportRunState } from '../src/views/import/useImportRun'
import { product, sensorReading } from './fixtures'

const inspection: ImportInspection = {
  importId: 'job-1',
  entity: 'Inventory.Product',
  fileName: 'products.csv',
  format: 'csv',
  encoding: 'utf-8',
  delimiter: 'semicolon',
  sheets: null,
  sheet: 0,
  headerRow: 1,
  rowCount: 3,
  columns: [
    { index: 0, header: 'Kod', samples: ['P-1'], suggested: 'Sku' },
    { index: 1, header: 'Ad', samples: ['Drill'], suggested: 'Name' },
    { index: 2, header: 'Kategori', samples: ['Tools'], suggested: 'CategoryId', suggestedMatch: 'display' },
    { index: 3, header: 'Name', samples: ['x'], suggested: 'Name', duplicate: true },
    { index: 4, header: 'Errors', samples: [], errorsColumn: true },
    { index: 5, header: 'Unknown', samples: ['?'] },
  ],
  members: [
    { name: 'Id', caption: 'Id', dataType: 'guid', required: false, create: false, write: false, match: true, isKey: true },
    { name: 'Sku', caption: 'SKU', dataType: 'string', required: true, create: true, write: true, match: true },
    { name: 'Name', caption: 'Name', dataType: 'string', required: true, create: true, write: true },
    { name: 'Price', caption: 'Price', dataType: 'decimal', required: false, create: true, write: true },
    { name: 'CategoryId', caption: 'Category', dataType: 'guid', required: false, create: true, write: true, reference: 'Inventory.Category', matchModes: ['display', 'id'] },
  ],
  matchMember: 'Sku',
  detected: { numberFormat: 'comma', dateFormat: 'dmy', ambiguousNumbers: false },
  limits: { maxRows: 50000, maxColumns: 200, maxBytes: 20971520, maxAtomicRows: 5000 },
  expiresAt: '2026-12-07T10:00:00Z',
}

const summary = { total: 15, new: 8, update: 2, unchanged: 0, error: 5, skipped: 0, failed: 0 }

describe('import model', () => {
  it('starts from the suggestions, skipping duplicate headers and the errors column', () => {
    const state = initialMapping(inspection, 'Europe/Istanbul')
    expect(state.columns[0]).toEqual({ member: 'Sku', match: undefined })
    expect(state.columns[2]).toEqual({ member: 'CategoryId', match: 'display' })
    expect(state.columns[3]!.member).toBeNull()
    expect(state.columns[4]!.member).toBeNull()
    expect(state.columns[5]!.member).toBeNull()
    expect(state.numberFormat).toBe('comma')
    expect(matchColumn(state, inspection)?.name).toBe('Sku')
    expect(requiredMissing(state, inspection)).toEqual([])
    expect(canPreview(state)).toBe(true)
  })

  it('moves a member to the column that chose it last and builds the canonical request', () => {
    let state = initialMapping(inspection, 'Europe/Istanbul')
    state = applyChoice(state, inspection, 5, 'Name')
    expect(state.columns[1]!.member).toBeNull()
    expect(requiredMissing(state, inspection)).toEqual([])
    state = applyChoice(state, inspection, 5, null)
    expect(requiredMissing(state, inspection).map((m) => m.name)).toEqual(['Name'])
    state = applyMatch(state, 2, 'id')
    const request = mappingRequest(state)
    expect(request.columns.map((c) => c.index)).toEqual([0, 1, 2, 3, 4, 5])
    expect(request.columns[2]).toEqual({ index: 2, member: 'CategoryId', match: 'id' })
    expect(request.columns[5]).toEqual({ index: 5, member: null })
    expect(request.options).toEqual({ numberFormat: 'comma', dateFormat: 'dmy', timeZone: 'Europe/Istanbul', emptyCells: 'keep' })
    const none = Object.keys(state.columns).reduce((s, k) => applyChoice(s, inspection, Number(k), null), state)
    expect(canPreview(none)).toBe(false)
    expect(matchColumn(none, inspection)).toBeUndefined()
  })

  it('decides which commit modes are possible', () => {
    expect(writableRows(summary)).toBe(10)
    expect(canCommit('validOnly', summary, 5000)).toBe(true)
    expect(canCommit('allOrNothing', summary, 5000)).toBe(false)
    expect(allOrNothingBlocked(summary, 5000)).toBe(true)
    const clean = { ...summary, error: 0, total: 10 }
    expect(canCommit('allOrNothing', clean, 5000)).toBe(true)
    expect(canCommit('allOrNothing', clean, 9)).toBe(false)
    expect(canCommit('validOnly', { ...clean, new: 0, update: 0, unchanged: 10 }, 5000)).toBe(false)
    expect(progressPercent({ done: 5, new: 0, update: 0, unchanged: 0, error: 0 }, 20)).toBe(25)
    expect(progressPercent(null, 20)).toBe(0)
  })

  it('maps problem codes to wizard texts and reads cell messages', () => {
    const stale = new KeelApiError(409, { status: 409, code: 'import.previewStale', detail: 'x' }, '409')
    expect(isStale(stale)).toBe(true)
    expect(problemMessage(stale)).toBe('The data or mapping changed since the preview. Run the preview again.')
    expect(problemMessage(new KeelApiError(429, { status: 429, detail: 'slow down' }, '429'))).toBe('Another import is running. Try again in a moment.')
    expect(problemMessage(new KeelApiError(400, { status: 400, code: 'import.empty', detail: 'The file has no data rows.' }, '400'))).toBe('The file has no data rows.')
    const row = { row: 7, status: 'error' as const, cells: ['P-103', 'x', 'Elektronk'], errors: { '2': ["No Category matches 'Elektronk'."], '': ['Row'] } }
    expect(cellErrors(row, 2)).toEqual(["No Category matches 'Elektronk'."])
    expect(cellErrors(row, 0)).toEqual([])
    expect(rowErrors(row)).toEqual(['Row'])
  })

  it('is offered for importable regular entities and never in a view-as session', () => {
    expect(canImport(product)).toBe(true)
    expect(canImport({ ...product, operations: { ...product.operations, import: false } })).toBe(false)
    expect(canImport({ ...sensorReading, operations: { ...sensorReading.operations, import: true } })).toBe(false)
    const meta = { entities: [product] } as unknown as MetaDocument
    expect(canImport(readOnlyMeta(meta).entities[0]!)).toBe(false)
  })

  it('folds stream events and turns an error event into a KeelApiError', () => {
    let state: ImportRunState = { running: true, total: 0, progress: null, result: null, error: null }
    state = foldEvent(state, { event: 'start', total: 15, batchSize: 500, mode: 'preview' })
    state = foldEvent(state, { event: 'progress', done: 15, new: 8, update: 2, unchanged: 0, error: 5 })
    expect(state.total).toBe(15)
    expect(state.progress?.done).toBe(15)
    state = foldEvent(state, { event: 'error', status: 503, code: 'timeout', detail: 'Too slow.' })
    expect(state.error).toBeInstanceOf(KeelApiError)
    expect((state.error as KeelApiError).problem?.code).toBe('timeout')
  })
})

describe('import api', () => {
  const sse = (events: [string, unknown][]) =>
    new Response(events.map(([name, data]) => `event: ${name}\ndata: ${JSON.stringify(data)}\n\n`).join(''), {
      status: 200,
      headers: { 'Content-Type': 'text/event-stream' },
    })

  it('uploads the raw file with its name, streams the preview and pages rows', async () => {
    const calls: { url: string; init: RequestInit }[] = []
    const fetch = (async (url: string, init: RequestInit) => {
      calls.push({ url, init })
      if (url.endsWith('/import')) return new Response(JSON.stringify(inspection), { status: 201, headers: { 'Content-Type': 'application/json' } })
      if (url.endsWith('/preview'))
        return sse([
          ['start', { total: 15, batchSize: 500, mode: 'preview' }],
          ['progress', { done: 15, new: 8, update: 2, unchanged: 0, error: 5 }],
          ['result', { status: 'previewed', hash: 'h1', summary, warnings: [] }],
        ])
      return new Response(JSON.stringify({ total: 0, columns: [], rows: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }) as unknown as typeof globalThis.fetch
    const client = new KeelClient({ baseUrl: 'http://api', fetch })
    const file = Object.assign(new Blob(['Kod;Ad\r\nP-1;Drill\r\n'], { type: 'text/csv' }), { name: 'ürünler.csv' })
    const uploaded = await client.imports.upload('Inventory.Product', file)
    expect(uploaded.importId).toBe('job-1')
    expect(calls[0]!.url).toBe('http://api/data/Inventory.Product/import')
    expect((calls[0]!.init.headers as Record<string, string>)['X-File-Name']).toBe(encodeURIComponent('ürünler.csv'))
    expect(calls[0]!.init.body).toBeInstanceOf(Blob)

    const events: ImportStreamEvent[] = []
    for await (const e of client.imports.preview('job-1', mappingRequest(initialMapping(inspection)))) events.push(e)
    expect(events.map((e) => e.event)).toEqual(['start', 'progress', 'result'])
    expect(events[2]).toMatchObject({ event: 'result', hash: 'h1', summary: { new: 8 } })
    expect((calls[1]!.init.headers as Record<string, string>).Accept).toBe('text/event-stream')

    await client.imports.rows('job-1', { status: 'error', skip: 100, take: 100 })
    expect(calls[2]!.url).toBe('http://api/imports/job-1/rows?status=error&skip=100&take=100')
  })

  it('throws problems raised before the stream starts', async () => {
    const fetch = (async () =>
      new Response(JSON.stringify({ status: 409, code: 'import.previewStale', detail: 'stale' }), {
        status: 409,
        headers: { 'Content-Type': 'application/problem+json' },
      })) as unknown as typeof globalThis.fetch
    const client = new KeelClient({ baseUrl: 'http://api', fetch })
    const run = async () => {
      for await (const _ of client.imports.commit('job-1', { mode: 'validOnly', hash: 'h' })) void _
    }
    await expect(run()).rejects.toSatisfy((e: unknown) => isStale(e))
  })
})
