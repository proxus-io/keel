import areasJson from '../../../../../samples/DemoCenter.Module/catalog/areas.json'
import type { Area, Feature } from './types'

// Every feature.json of the module, read at build time (eager: the catalog is small and drives the navigation).
const files = import.meta.glob<Omit<Feature, 'folder'>>('../../../../../samples/DemoCenter.Module/Features/*/*/feature.json', {
  eager: true,
  import: 'default',
})

const PREFIX = '../../../../../'

export const areas: Area[] = [...(areasJson as Area[])].sort((a, b) => a.order - b.order)

const areaOrder = new Map(areas.map((a, i) => [a.id, i]))

export const features: Feature[] = Object.entries(files)
  .map(([path, f]) => ({ ...f, folder: path.slice(PREFIX.length, path.lastIndexOf('/')) }))
  .sort((a, b) => (areaOrder.get(a.area) ?? 99) - (areaOrder.get(b.area) ?? 99) || a.order - b.order || a.id.localeCompare(b.id))

export const featureById = (id: string): Feature | undefined => features.find((f) => f.id === id)

export const featuresOf = (areaId: string) => features.filter((f) => f.area === areaId)

/** "Start here": ordered P1 features that are ready. */
export const tour = (): Feature[] =>
  [
    'start.first-entity',
    'model.references',
    'lists.sort-filter-group',
    'detail.form',
    'views.layout',
    'security.member',
    'security.object',
    'actions.simple',
  ]
    .map(featureById)
    .filter((f): f is Feature => !!f && f.status !== 'planned')

/** Most recent first, by updated ?? since. */
export const whatsNew = (count = 10): Feature[] =>
  [...features]
    .filter((f) => f.status !== 'planned')
    .sort((a, b) => (b.updated ?? b.since).localeCompare(a.updated ?? a.since) || a.id.localeCompare(b.id))
    .slice(0, count)
