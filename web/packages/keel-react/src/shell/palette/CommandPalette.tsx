import { ActionIcon, Tooltip, useComputedColorScheme } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { createSpotlight, Spotlight, type SpotlightActionGroupData } from '@mantine/spotlight'
import {
  IconClock,
  IconMoon,
  IconPalette,
  IconPlus,
  IconSearch,
  IconSettings,
  IconSun,
  IconTable,
  IconTerminal2,
} from '@tabler/icons-react'
import { useLocation, useNavigate } from '@tanstack/react-router'
import { useEffect, useState, useSyncExternalStore, type ReactNode } from 'react'
import { useMeta, useObject } from '../../api/hooks'
import { useKeel } from '../../context'
import { formatValue } from '../../format'
import { t } from '../../i18n/i18n'
import { displayMember, findEntity } from '../../model'
import { useColorSchemeChoice } from '../../settings/SettingsSync'
import { useKeelTheme } from '../../theme/KeelThemeProvider'
import { paths } from '../paths'
import {
  appCommands,
  builtInCommands,
  paletteSourcesVersion,
  parseRecent,
  pushRecent,
  recentKey,
  recordOfPath,
  subscribePaletteSources,
  type PaletteCommand,
  type RecentRecord,
} from './paletteCommands'

/** The shell's palette store (separate from Mantine's global `spotlight`, so an app's own Spotlight keeps working). */
const [store, palette] = createSpotlight()

/** Opens the shell's command palette (e.g. from an app button). */
export const openCommandPalette = (): void => palette.open()

const isMac = () => typeof navigator !== 'undefined' && /Mac|iPhone|iPad/.test(navigator.platform)

/** Header button that opens the palette (the shortcut is Ctrl+K, ⌘K on macOS). */
export function CommandPaletteButton() {
  const label = `${t('palette.open')} (${isMac() ? '⌘K' : 'Ctrl+K'})`
  return (
    <Tooltip label={label}>
      <ActionIcon variant="default" size="md" aria-label={label} onClick={openCommandPalette} data-testid="keel-palette-button">
        <IconSearch size={16} />
      </ActionIcon>
    </Tooltip>
  )
}

/** Records the record shown at the current route (`/<entity>/<id>`) as the user's most recent one, captioned by its display member. */
function useRecentTracking(setRecent: (update: (prev: RecentRecord[]) => RecentRecord[]) => void) {
  const location = useLocation()
  const meta = useMeta()
  const target = recordOfPath(location.pathname)
  const entity = target ? findEntity(meta.data, target.entityId) : undefined
  const readable = !!entity?.operations.read
  // Shares the detail view's query (same key): no extra request.
  const object = useObject(entity?.id ?? '', readable && target ? target.id : undefined)
  const display = entity ? displayMember(entity) : undefined
  const value = object.data && display ? object.data[display.name] : undefined
  const caption = display && value !== undefined && value !== null && value !== '' ? formatValue(value, display.dataType, display) : null
  const entityId = entity?.id
  const id = target?.id
  useEffect(() => {
    if (!entityId || !id || !caption) return
    setRecent((prev) => (prev[0]?.entityId === entityId && prev[0].id === id && prev[0].caption === caption ? prev : pushRecent(prev, { entityId, id, caption })))
  }, [entityId, id, caption, setRecent])
}

const icons: Record<string, ReactNode> = {
  go: <IconTable size={16} />,
  new: <IconPlus size={16} />,
  recent: <IconClock size={16} />,
  settings: <IconSettings size={16} />,
  theme: <IconPalette size={16} />,
}

/**
 * The command palette (Ctrl/Cmd+K) of {@link KeelShell}: go to any navigation item, create a new object of an entity the caller may create,
 * reopen recent records (this device, per user), open the settings, switch light / dark and theme presets, plus the commands apps register
 * with `registerPaletteCommands`. Everything comes from the caller's trimmed meta, so it offers only what the user may open; the server
 * still checks every request.
 */
export function CommandPalette() {
  const meta = useMeta()
  const navigate = useNavigate()
  const { user } = useKeel()
  const theme = useKeelTheme()
  const scheme = useColorSchemeChoice()
  const computed = useComputedColorScheme('light', { getInitialValueInEffect: true })
  const [stored, setStored] = useLocalStorage<string>({ key: recentKey(user?.id), defaultValue: '[]', getInitialValueInEffect: false })
  const recent = parseRecent(stored)
  const [setRecent] = useState(() => (update: (prev: RecentRecord[]) => RecentRecord[]) =>
    setStored((raw) => JSON.stringify(update(parseRecent(raw ?? '[]')))),
  )
  useRecentTracking(setRecent)
  useSyncExternalStore(subscribePaletteSources, paletteSourcesVersion, paletteSourcesVersion)

  const go = (to: string) => void navigate({ to })
  const commandsGroup = t('palette.commands')
  const commands: PaletteCommand[] = [...builtInCommands(meta.data, recent, go)]
  commands.push({ id: 'cmd:settings', label: t('palette.settings'), group: commandsGroup, run: () => go(paths.settings()) })
  const forced = theme?.resolved.forceColorScheme
  if (!forced && !scheme.locked) {
    const next = computed === 'dark' ? 'light' : 'dark'
    commands.push({
      id: 'cmd:scheme',
      label: next === 'dark' ? t('palette.themeDark') : t('palette.themeLight'),
      group: commandsGroup,
      icon: next === 'dark' ? <IconMoon size={16} /> : <IconSun size={16} />,
      run: () => scheme.set(next),
    })
  }
  if (theme && !theme.settingsPreset?.locked)
    for (const preset of theme.presets)
      if (preset.id !== theme.presetId)
        commands.push({ id: `cmd:theme:${preset.id}`, label: t('palette.themePreset', { preset: preset.label }), group: commandsGroup, run: () => theme.setPreset(preset.id) })
  commands.push(...appCommands({ meta: meta.data, navigate: go }))

  // Spotlight groups keep the section order: Recent first, then Go to, Create, Commands and the apps' groups.
  const order = [t('palette.recent'), t('palette.navigate'), t('palette.new'), commandsGroup]
  const groups = new Map<string, SpotlightActionGroupData>()
  for (const c of commands) {
    const name = c.group ?? commandsGroup
    const kind = c.id.split(':')[0] ?? ''
    const group = groups.get(name) ?? { group: name, actions: [] }
    group.actions.push({
      id: c.id,
      label: c.label,
      description: c.description,
      keywords: c.keywords,
      leftSection: c.icon ?? icons[kind === 'cmd' ? (c.id.startsWith('cmd:theme') ? 'theme' : 'settings') : kind] ?? <IconTerminal2 size={16} />,
      onClick: c.run,
      'data-testid': `keel-palette-${c.id}`,
    } as SpotlightActionGroupData['actions'][number])
    groups.set(name, group)
  }
  const actions = [...groups.values()].sort((a, b) => rank(order, a.group) - rank(order, b.group))

  return (
    <Spotlight
      store={store}
      actions={actions}
      shortcut={['mod + K']}
      tagsToIgnore={[]}
      nothingFound={t('palette.nothing')}
      highlightQuery
      scrollable
      maxHeight={420}
      searchProps={{ placeholder: t('palette.placeholder'), leftSection: <IconSearch size={18} />, 'aria-label': t('palette.open') }}
      data-testid="keel-palette"
    />
  )
}

const rank = (order: readonly string[], group: string): number => {
  const i = order.indexOf(group)
  return i < 0 ? order.length : i
}
