import type { ReactNode } from 'react'
import type { MetaDocument } from '../../api/types'
import { t } from '../../i18n/i18n'
import { paths } from '../paths'

/** One entry of the command palette (Ctrl/Cmd+K). */
export interface PaletteCommand {
  /** Unique id (also the test id `keel-palette-<id>`). */
  id: string
  label: string
  description?: string
  /** Section caption (Go to, Create, Recent, Commands, or the app's own). */
  group?: string
  /** Extra search terms. */
  keywords?: string[]
  icon?: ReactNode
  run: () => void
}

/** What a command source gets: the caller's trimmed meta (only what the user may see) and navigation. */
export interface PaletteContext {
  meta: MetaDocument | undefined
  navigate: (to: string) => void
}

/** Commands contributed by an app; called whenever the palette opens. Use `meta` to offer only what the caller may do. */
export type PaletteCommandSource = (context: PaletteContext) => readonly PaletteCommand[]

const sources = new Set<PaletteCommandSource>()
let version = 0
const listeners = new Set<() => void>()

/** Registers app commands in the shell's command palette; returns the unregister function. */
export const registerPaletteCommands = (source: PaletteCommandSource): (() => void) => {
  sources.add(source)
  version++
  listeners.forEach((l) => l())
  return () => {
    sources.delete(source)
    version++
    listeners.forEach((l) => l())
  }
}

/** For useSyncExternalStore: re-render when app sources change. */
export const subscribePaletteSources = (listener: () => void): (() => void) => {
  listeners.add(listener)
  return () => listeners.delete(listener)
}
export const paletteSourcesVersion = (): number => version

/** Commands of every registered app source (a failing source is skipped). */
export const appCommands = (context: PaletteContext): PaletteCommand[] =>
  [...sources].flatMap((source) => {
    try {
      return [...source(context)]
    } catch {
      return []
    }
  })

// ------------------------------------------------------------------ recent records (client-side MRU)

/** A recently opened record (stored per user in local storage; never trusted for access: the server checks on open). */
export interface RecentRecord {
  entityId: string
  id: string
  caption: string
}

export const MAX_RECENT = 10

/** Local storage key of a user's recent records. */
export const recentKey = (userId: string | null | undefined): string => `keel.recent:${userId ?? 'anonymous'}`

/** Parses stored recent records, dropping anything malformed. */
export const parseRecent = (raw: string | null): RecentRecord[] => {
  if (!raw) return []
  try {
    const value: unknown = JSON.parse(raw)
    if (!Array.isArray(value)) return []
    return value
      .filter(
        (r): r is RecentRecord =>
          !!r && typeof r === 'object' && typeof r.entityId === 'string' && typeof r.id === 'string' && typeof r.caption === 'string',
      )
      .slice(0, MAX_RECENT)
  } catch {
    return []
  }
}

/** `record` first, without an older entry of the same object, at most {@link MAX_RECENT}. */
export const pushRecent = (list: readonly RecentRecord[], record: RecentRecord): RecentRecord[] => [
  record,
  ...list.filter((r) => r.entityId !== record.entityId || r.id !== record.id).slice(0, MAX_RECENT - 1),
]

/** The record a shell path opens (`/<entity>/<id>` relative to the router's base; not `/<entity>/new` or `/_keel/...`), or null. */
export const recordOfPath = (pathname: string): { entityId: string; id: string } | null => {
  const parts = pathname.split('/').filter(Boolean)
  if (parts.length !== 2) return null
  const [entityId, id] = parts.map((p) => decodeURIComponent(p)) as [string, string]
  if (entityId.startsWith('_keel') || id === 'new') return null
  return { entityId, id }
}

// ------------------------------------------------------------------ built-in commands

/**
 * The built-in commands for the caller: Go to (navigation items: entities the caller may navigate and read, plus the admin pages it may
 * open), Create (entities it may create and navigate to) and recent records of entities it can still read.
 */
export const builtInCommands = (meta: MetaDocument | undefined, recent: readonly RecentRecord[], navigate: (to: string) => void): PaletteCommand[] => {
  if (!meta) return []
  const go = t('palette.navigate')
  const commands: PaletteCommand[] = []
  for (const group of meta.navigation) {
    for (const item of group.items) {
      commands.push({
        id: `go:${item.entityId}`,
        label: item.caption,
        description: group.caption ?? group.group,
        group: go,
        keywords: [item.entityId],
        run: () => navigate(paths.list(item.entityId)),
      })
    }
  }
  const pages: Array<[boolean, string, string]> = [
    [!!meta.branding?.canEdit, 'branding', paths.branding()],
    [!!meta.users?.canAdmin, 'users', paths.users()],
    [!!(meta.administrative && meta.securityTools), 'security', paths.security()],
    [!!meta.alarms, 'alarms', paths.alarms()],
    [meta.entities.some((e) => e.businessZone?.calendar || e.members.some((m) => m.workCalendar)), 'calendars', paths.calendars()],
  ]
  for (const [allowed, id, path] of pages)
    if (allowed) commands.push({ id: `go:_keel.${id}`, label: t(`${id}.nav`), group: go, run: () => navigate(path) })
  if (meta.alarms)
    commands.push({
      id: 'go:_keel.alarms.critical',
      label: t('alarms.paletteCritical'),
      group: go,
      keywords: ['alarm', 'critical'],
      run: () => navigate(paths.alarms({ severity: 'critical', state: 'open' })),
    })

  const create = t('palette.new')
  for (const entity of meta.entities)
    if (entity.key && entity.operations.create && entity.operations.navigate)
      commands.push({
        id: `new:${entity.id}`,
        label: t('palette.newEntity', { entity: entity.caption }),
        group: create,
        keywords: [entity.id, entity.caption],
        run: () => navigate(paths.create(entity.id)),
      })

  const readable = new Map(meta.entities.filter((e) => e.operations.read && e.operations.navigate).map((e) => [e.id, e]))
  const recentGroup = t('palette.recent')
  for (const r of recent) {
    const entity = readable.get(r.entityId)
    if (!entity) continue
    commands.push({
      id: `recent:${r.entityId}:${r.id}`,
      label: r.caption,
      description: entity.caption,
      group: recentGroup,
      run: () => navigate(paths.detail(r.entityId, r.id)),
    })
  }
  return commands
}
