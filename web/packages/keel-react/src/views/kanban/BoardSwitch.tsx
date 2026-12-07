import { SegmentedControl } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { useSearch } from '@tanstack/react-router'
import { useState, type ReactNode } from 'react'
import type { EntityMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import { boardsOf, GRID, initialBoard } from './kanbanModel'

/** `?board=<name>` (or `?board=grid`) opens a list as that board; read once per list instance. */
const useBoardParam = (): string | undefined => {
  const search = useSearch({ strict: false }) as Record<string, unknown>
  return typeof search.board === 'string' && search.board.length > 0 ? search.board : undefined
}

/**
 * Grid / board choice of a top-level list with `[Kanban]` boards: the URL (`?board=`) wins, then the user's last choice (local storage per
 * view), then the default board. `switcher` is the toolbar control (null when the entity has no boards or the list is nested).
 */
export function useBoardChoice(entity: EntityMeta, viewId: string, enabled: boolean): { board: string | null; switcher: ReactNode } {
  const boards = enabled ? boardsOf(entity) : []
  const requested = useBoardParam()
  const [stored, setStored] = useLocalStorage<string | null>({ key: `keel.board:${viewId}`, defaultValue: null, getInitialValueInEffect: false })
  // A URL choice applies until the user switches in this list instance (the switch is remembered as the stored choice).
  const [urlUsed, setUrlUsed] = useState(false)
  if (boards.length === 0) return { board: null, switcher: null }
  const board = initialBoard(entity, urlUsed ? undefined : requested, stored)
  const choose = (value: string) => {
    setStored(value)
    setUrlUsed(true)
  }
  const switcher = (
    <SegmentedControl
      size="xs"
      data-testid="keel-board-switch"
      aria-label={t('kanban.view')}
      value={board ?? GRID}
      onChange={choose}
      data={[{ value: GRID, label: t('kanban.grid') }, ...boards.map((b) => ({ value: b.name, label: t('kanban.board', { caption: b.caption }) }))]}
    />
  )
  return { board, switcher }
}
