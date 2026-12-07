// Fake metadata for the dashboard builder tests: a telemetry entity, a machine entity with series and a business entity.
import type { EntityMeta, MemberMeta, MetaDocument } from '../src/api/types'

const member = (name: string, dataType: MemberMeta['dataType'], extra: Partial<MemberMeta> = {}): MemberMeta => ({
  id: name, name, dataType, caption: name, order: 0, required: false, nullable: true, filterable: true, sortable: true, groupable: true,
  canRead: true, canWrite: true, canCreate: true, ...extra,
})

const entity = (id: string, kind: 'entity' | 'telemetry', members: MemberMeta[], extra: Partial<EntityMeta> = {}): EntityMeta => ({
  id, name: id.split('.').pop()!, module: 'Demo', caption: id.split('.').pop()!, kind, key: kind === 'entity' ? 'Id' : null, display: 'Name',
  navigationGroup: 'Demo', operations: { read: true, write: true, create: true, delete: true, navigate: true },
  members, listView: { id: `${id}.ListView`, columns: members.map((m) => m.name) }, detailView: { id: `${id}.DetailView`, items: [] }, ...extra,
}) as EntityMeta

export const telemetry = entity('Demo.Reading', 'telemetry', [
  member('Time', 'dateTime'), member('Line', 'string'), member('Temperature', 'double'), member('Pressure', 'double'),
], { time: 'Time' })

export const machine = entity('Demo.Machine', 'entity', [member('Id', 'guid', { isKey: true }), member('Name', 'string')], {
  series: [
    { name: 'Speed', caption: 'Speed', unit: 'rpm', interpolation: 'linear', aggregate: 'avg', defaultRange: '1h' },
    { name: 'State', caption: 'State', unit: null, interpolation: 'step', aggregate: 'last', defaultRange: '1h' },
  ],
})

export const order = entity('Demo.Order', 'entity', [
  member('Id', 'guid', { isKey: true }), member('Status', 'enum', { enumValues: [{ name: 'Open', value: 0, caption: 'Open' }] }),
  member('Customer', 'guid', { reference: 'Demo.Customer' }), member('Total', 'decimal'), member('PlacedAt', 'dateTime'),
])

export const fakeMeta = (entities: EntityMeta[], alarms = false): MetaDocument =>
  ({ navigation: [], entities, ...(alarms ? { alarms: { canHandle: true, rules: [] } } : {}) }) as unknown as MetaDocument
