// The dashboard list page's model: folder tree from folder paths, search / tag / tab filtering, and navigation order (starred, recent).

import type { DashboardSummary } from '../../model/wire'

export type ListTab = 'all' | 'personal' | 'shared'

export interface FolderNode {
  /** Full path ("Plants/Istanbul"). */
  path: string
  name: string
  /** Dashboards in this folder and below. */
  count: number
  children: FolderNode[]
}

const fold = (s: string) => s.toLocaleLowerCase()

/** Normalized folder path: trimmed segments, no empty ones. */
export const normalizeFolder = (folder: string | undefined): string =>
  (folder ?? '').split('/').map((s) => s.trim()).filter(Boolean).join('/')

/** Folder tree of the dashboards (sorted by name; root dashboards are not a node). */
export const folderTree = (items: readonly DashboardSummary[]): FolderNode[] => {
  const root: FolderNode = { path: '', name: '', count: 0, children: [] }
  for (const item of items) {
    const parts = normalizeFolder(item.folder).split('/').filter(Boolean)
    let node = root
    let path = ''
    for (const part of parts) {
      path = path ? `${path}/${part}` : part
      let child = node.children.find((c) => c.name === part)
      if (!child) {
        child = { path, name: part, count: 0, children: [] }
        node.children.push(child)
      }
      child.count++
      node = child
    }
  }
  const sort = (nodes: FolderNode[]): FolderNode[] =>
    nodes.sort((a, b) => a.name.localeCompare(b.name)).map((n) => ({ ...n, children: sort(n.children) }))
  return sort(root.children)
}

export const isShared = (item: DashboardSummary): boolean => item.kind === 'code' || item.sharing.scope !== 'personal'

export interface ListFilter {
  search: string
  /** Folder path ('' = every folder). */
  folder: string
  tags: readonly string[]
  tab: ListTab
}

export const filterDashboards = (items: readonly DashboardSummary[], filter: ListFilter): DashboardSummary[] => {
  const words = fold(filter.search).split(/\s+/).filter(Boolean)
  const folder = normalizeFolder(filter.folder)
  return items.filter((item) => {
    if (filter.tab === 'personal' && isShared(item)) return false
    if (filter.tab === 'shared' && !isShared(item)) return false
    const path = normalizeFolder(item.folder)
    if (folder && path !== folder && !path.startsWith(`${folder}/`)) return false
    if (filter.tags.some((t) => !item.tags.includes(t))) return false
    if (words.length === 0) return true
    const haystack = fold([item.title, path, item.ownerName ?? '', ...item.tags].join(' '))
    return words.every((w) => haystack.includes(w))
  })
}

export const allTags = (items: readonly DashboardSummary[]): string[] =>
  [...new Set(items.flatMap((i) => i.tags))].sort((a, b) => a.localeCompare(b))

/** Sort for the list: starred first, then most recently updated, then title. */
export const sortDashboards = (items: readonly DashboardSummary[], starred: readonly string[]): DashboardSummary[] =>
  [...items].sort(
    (a, b) =>
      Number(starred.includes(b.id)) - Number(starred.includes(a.id)) ||
      (b.updatedAt ?? '').localeCompare(a.updatedAt ?? '') ||
      a.title.localeCompare(b.title),
  )

/** Runtime dashboards for the navigation: starred, then recently opened, then by title; at most `max`. */
export const navigationOrder = (
  items: readonly DashboardSummary[],
  starred: readonly string[],
  recent: readonly string[],
  max: number,
): DashboardSummary[] => {
  const rank = (d: DashboardSummary) => {
    const s = starred.indexOf(d.id)
    if (s >= 0) return s
    const r = recent.indexOf(d.id)
    return r >= 0 ? 1000 + r : 1_000_000
  }
  return items
    .filter((d) => d.kind === 'runtime')
    .sort((a, b) => rank(a) - rank(b) || a.title.localeCompare(b.title))
    .slice(0, max)
}
