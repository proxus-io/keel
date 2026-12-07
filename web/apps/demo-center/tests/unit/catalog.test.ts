import { describe, expect, it } from 'vitest'
import { areas, featureById, features, tour, whatsNew } from '../../src/catalog/catalog'
import { searchFeatures } from '../../src/catalog/search'
import { extract } from '../../src/code/regions'
import { hasSource, loadSource, normalize } from '../../src/code/sources'
import { embedUrl } from '../../src/center/DemoFrame'

describe('catalog', () => {
  it('loads every feature.json with its folder', () => {
    expect(features.length).toBeGreaterThanOrEqual(14)
    expect(featureById('start.first-entity')?.folder).toBe('samples/DemoCenter.Module/Features/Start/FirstEntity')
    expect(new Set(features.map((f) => f.id)).size).toBe(features.length)
  })

  it('orders features by area order', () => {
    const order = areas.map((a) => a.id)
    const indices = features.map((f) => order.indexOf(f.area))
    expect(indices.every((v, i) => i === 0 || v >= indices[i - 1]!)).toBe(true)
    expect(indices.every((i) => i >= 0)).toBe(true)
  })

  it('every code path is bundled and every region exists', async () => {
    for (const f of features)
      for (const ref of f.code) {
        expect(hasSource(ref.path), `${f.id}: ${ref.path}`).toBe(true)
        const text = await loadSource(ref.path)
        expect(extract(text, ref.region), `${f.id}: ${ref.path}#${ref.region}`).not.toBeNull()
      }
  })

  it('search matches covers and entity ids', () => {
    expect(searchFeatures(features, 'DenyMembers').map((f) => f.id)).toContain('security.member')
    expect(searchFeatures(features, 'Demo.LeaveRequest').map((f) => f.id)).toContain('logic.state-machine')
    expect(searchFeatures(features, '').length).toBe(features.length)
  })

  it('tour and whats new only show existing, non-planned features', () => {
    expect(tour().length).toBeGreaterThan(4)
    expect(whatsNew(5).length).toBe(5)
  })
})

describe('sources and embed urls', () => {
  it('normalizes glob keys to repo-relative paths', () => {
    expect(normalize('../../../../../samples/DemoCenter.Module/Shared/DemoRoles.cs')).toBe('samples/DemoCenter.Module/Shared/DemoRoles.cs')
    expect(normalize('../registry.ts')).toBe('web/apps/demo-center/src/registry.ts')
  })

  it('builds embed urls per demo kind', () => {
    expect(embedUrl({ label: 'l', kind: 'list', entity: 'Demo.Order' }, 'admin')).toBe('/embed/admin/Demo.Order')
    expect(embedUrl({ label: 'd', kind: 'detail', entity: 'Demo.Book', id: 'x', view: 'Demo.Book.Showcase.DetailView' }, 'viewer', true)).toBe(
      '/embed/viewer/Demo.Book/x?view=Demo.Book.Showcase.DetailView&shell=1',
    )
    expect(embedUrl({ label: 'n', kind: 'create', entity: 'Demo.Ticket', live: true }, 'clerk')).toBe('/embed/clerk/Demo.Ticket/new?live=1')
    expect(embedUrl({ label: 'p', kind: 'page', page: '/_keel/security' }, 'admin')).toBe('/embed/admin/_keel/security')
    expect(embedUrl({ label: 'p', kind: 'page', page: 'relative' }, 'admin')).toBeNull()
    expect(embedUrl({ label: 'q', kind: 'page', page: '/Demo.Book?settings=server&shell=1' }, 'manager', true)).toBe('/embed/manager/Demo.Book?settings=server&shell=1')
  })
})
