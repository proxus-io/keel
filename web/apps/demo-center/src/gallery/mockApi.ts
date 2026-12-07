import type { EntityMeta, MetaDocument, QueryRequest, Row } from '@keel/react'
import { product, sensorReading } from '../../../../packages/keel-react/tests/fixtures'

/**
 * A fake Keel API for the gallery (dev only): the captured Product and SensorReading metadata of the keel-react tests plus a Category
 * entity, with deterministic rows. Enough for the shell, list, detail and lookup views to render without a server.
 */
const member = (entity: string, name: string, dataType: string, order: number, extra: Record<string, unknown> = {}) => ({
  id: `${entity}.${name}`,
  name,
  dataType,
  caption: name,
  order,
  required: false,
  nullable: false,
  filterable: true,
  sortable: true,
  groupable: true,
  canRead: true,
  canWrite: true,
  canCreate: true,
  ...extra,
})

const category = {
  id: 'Inventory.Category',
  name: 'Category',
  module: 'Inventory',
  caption: 'Category',
  kind: 'entity',
  key: 'Id',
  display: 'Name',
  navigationGroup: 'Default',
  operations: { read: true, write: true, create: true, delete: true, navigate: true },
  members: [member('Inventory.Category', 'Id', 'guid', 0, { isKey: true, readOnly: true, canWrite: false }), member('Inventory.Category', 'Name', 'string', 1, { required: true })],
  listView: { id: 'Inventory.Category.ListView', columns: ['Name'] },
  detailView: { id: 'Inventory.Category.DetailView', items: ['Inventory.Category.Name'] },
} as unknown as EntityMeta

const entities: EntityMeta[] = [category, product, sensorReading]

const meta: MetaDocument = {
  roles: ['Administrator'],
  administrative: false,
  locale: 'en',
  locales: ['en', 'tr'],
  navigation: [
    { group: 'Default', caption: 'Inventory', items: [{ entityId: 'Inventory.Product', caption: 'Products', kind: 'entity' }, { entityId: 'Inventory.Category', caption: 'Categories', kind: 'entity' }] },
    { group: 'Telemetry', caption: 'Telemetry', items: [{ entityId: 'Telemetry.SensorReading', caption: 'Sensor readings', kind: 'telemetry' }] },
  ],
  entities,
}

const guid = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`
const names = ['Hex bolt M8', 'Washer 10 mm', 'Bearing 6204', 'Pump seal kit', 'Hydraulic hose', 'Pressure sensor', 'Relay 24 V', 'Cable gland', 'Gear oil 5 L', 'Filter cartridge']
const categories = ['Fasteners', 'Bearings', 'Hydraulics', 'Electrical', 'Consumables']

const productRow = (i: number): Row => ({
  Id: guid(i + 1),
  Name: `${names[i % names.length]} ${Math.floor(i / names.length) + 1}`,
  Sku: `SKU-${String(1000 + i * 7)}`,
  Price: Math.round((12.5 + i * 3.37) * 100) / 100,
  Cost: Math.round((7.25 + i * 1.91) * 100) / 100,
  Stock: (i * 37) % 420,
  Status: i % 7 === 0 ? 2 : i % 3 === 0 ? 0 : 1,
  CategoryId: guid(900 + (i % categories.length)),
  'Category.Name': categories[i % categories.length],
  OwnerId: guid(500 + (i % 3)),
  ReleasedOn: `2026-0${(i % 9) + 1}-1${i % 9}`,
  Attributes: { color: 'gray' },
  UpdatedAt: `2026-11-${String((i % 28) + 1).padStart(2, '0')}T08:${String(i % 60).padStart(2, '0')}:00Z`,
  _version: '1',
})
const categoryRow = (i: number): Row => ({ Id: guid(900 + i), Name: categories[i]!, _version: '1' })
const readingRow = (i: number): Row => ({
  DeviceId: `DEV-${(i % 4) + 1}`,
  Metric: i % 2 ? 'temperature' : 'pressure',
  Value: Math.round((20 + Math.sin(i / 3) * 5) * 100) / 100,
  Quality: 0,
  Timestamp: `2026-12-06T${String(10 + (i % 10)).padStart(2, '0')}:${String(i % 60).padStart(2, '0')}:00Z`,
})

const rowsOf = (entity: string): Row[] =>
  entity === 'Inventory.Product'
    ? Array.from({ length: 60 }, (_, i) => productRow(i))
    : entity === 'Inventory.Category'
      ? categories.map((_, i) => categoryRow(i))
      : Array.from({ length: 40 }, (_, i) => readingRow(i))

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** `fetch` for KeelClient: answers the gallery's requests from the fixtures (404 problem for anything else). */
export async function galleryFetch(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const url = new URL(typeof input === 'string' ? input : input instanceof URL ? input.href : input.url, 'http://gallery.local')
  const path = decodeURIComponent(url.pathname.replace(/^\/api/, ''))
  const method = (init?.method ?? 'GET').toUpperCase()
  if (path === '/meta') return json(meta)
  const query = /^\/(data|telemetry)\/([^/]+)\/query$/.exec(path)
  if (query && method === 'POST') {
    const request = JSON.parse(String(init?.body ?? '{}')) as QueryRequest
    const rows = rowsOf(query[2]!)
    if (!request.groupBy && request.aggregates) return json({ groups: [{ count: rows.length, aggregates: {} }], truncated: false })
    if (request.groupBy) {
      const counts = new Map<unknown, number>()
      for (const r of rows) counts.set(r[request.groupBy], (counts.get(r[request.groupBy]) ?? 0) + 1)
      return json({ groups: [...counts].map(([key, count]) => ({ key, count, aggregates: {} })), truncated: false })
    }
    return json({ rows, next: null })
  }
  const lookup = /^\/data\/([^/]+)\/lookup$/.exec(path)
  if (lookup) return json({ items: rowsOf(lookup[1]!), next: null })
  if (/^\/views\/[^/]+\/variants$/.test(path)) return json([])
  const single = /^\/data\/([^/]+)\/([^/]+)$/.exec(path)
  if (single && method === 'GET') {
    if (single[2] === 'new') return json({})
    const row = rowsOf(single[1]!).find((r) => r.Id === single[2])
    return row ? json(row) : json({ title: 'Not found', status: 404 }, 404)
  }
  return json({ title: 'Not available in the gallery', status: 404 }, 404)
}
