import { notifications } from '@mantine/notifications'
import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { actionErrorMessage, transitionRequest } from '../../actions/actions'
import { KeelApiError } from '../../api/client'
import { invalidateAfterWrite, keelKeys, useRunAction, versionOf } from '../../api/hooks'
import type { ActionMeta, EntityMeta, Row } from '../../api/types'
import { useKeel } from '../../context'
import { t } from '../../i18n/i18n'
import { canMove, columnOf, transitionFor, type Board, type KanbanColumn } from './kanbanModel'

/** Text of a refused move: validation messages of the object (e.g. from entity logic), else the action / problem message. */
export const moveErrorMessage = (error: unknown): string => {
  const invalid = error instanceof KeelApiError ? (error.problem?.invalidIds?.length ?? 0) : 0
  if (error instanceof KeelApiError && error.status === 400 && invalid === 0) {
    const messages = Object.values(error.fieldErrors).flat()
    if (messages.length > 0) return messages.join(' ')
  }
  return actionErrorMessage(error)
}

/** A move waiting for a reason / confirmation (transitions with `requireReason` or a confirmation text). */
export interface PendingDialog {
  key: string
  row: Row
  to: KanbanColumn
  action: ActionMeta
}

/**
 * Moves of one board: optimistic (the card shows in the target column at once), rolled back with a message when the server refuses.
 * State members run the transition (`POST /actions/{id}` with the object's version); other enums are saved with `PATCH` and `If-Match`
 * (409 ⇒ conflict message, the board refetches). Objects are loaded when a drag starts or the card menu opens, so guards (`$actions`) and
 * object permissions (`$canWrite`) refuse a drop visually before it happens.
 */
export function useKanbanMove(entity: EntityMeta, board: Board) {
  const { client } = useKeel()
  const queryClient = useQueryClient()
  const run = useRunAction(entity.id)
  const [pending, setPending] = useState<ReadonlyMap<string, { to: string; row: Row }>>(new Map())
  const [objects, setObjects] = useState<Readonly<Record<string, Row>>>({})
  const [dialog, setDialog] = useState<PendingDialog | null>(null)
  const key = entity.key
  const keyOf = (row: Row): string => (key ? String(row[key]) : '')

  // A settled move forgets the loaded object: its `$actions` / `$version` describe the state before the move.
  const settle = (k: string) => {
    setPending((prev) => {
      const next = new Map(prev)
      next.delete(k)
      return next
    })
    setObjects((prev) => {
      if (!(k in prev)) return prev
      const next = { ...prev }
      delete next[k]
      return next
    })
  }

  /** The loaded object of a card, while it is still in the card's state (a live update may have moved the card meanwhile). */
  const objectOf = (row: Row): Row | undefined => {
    const object = objects[keyOf(row)]
    return object && object[board.member.name] === row[board.member.name] ? object : undefined
  }

  /** Loads (or reuses) the object behind a card: `$actions`, `$canWrite` and `$version`. */
  const load = async (row: Row): Promise<Row | null> => {
    const id = keyOf(row)
    if (!id) return null
    try {
      const object = await queryClient.fetchQuery({
        queryKey: keelKeys.object(entity.id, id),
        queryFn: ({ signal }) => client.get(entity.id, id, signal),
        staleTime: 5_000,
      })
      setObjects((prev) => (prev[id] === object ? prev : { ...prev, [id]: object }))
      return object
    } catch {
      return null
    }
  }

  const fail = (error: unknown) => {
    const conflict = error instanceof KeelApiError && error.isConcurrencyConflict
    notifications.show({ color: 'red', title: t('kanban.moveFailed'), message: conflict ? t('kanban.conflict') : moveErrorMessage(error) })
    // The board shows the server's truth again (a conflict means the card changed meanwhile).
    void queryClient.invalidateQueries({ queryKey: keelKeys.entity(entity.id) })
  }

  const refuse = (column: KanbanColumn) => notifications.show({ color: 'yellow', message: t('kanban.refused', { column: column.caption }) })

  const execute = async (k: string, row: Row, to: KanbanColumn, action: ActionMeta | null, reason?: string) => {
    try {
      const object = await load(row)
      if (object && !canMove(entity, board, row, to, object)) {
        settle(k)
        return refuse(to)
      }
      if (action) {
        const transition = (object && transitionFor(entity, board, columnOf(board, row)?.name ?? '', to.name, object)) || action
        await run.mutateAsync({ actionId: transition.id, request: transitionRequest(entity, [row], reason), version: versionOf(object) })
      } else {
        await client.patch(entity.id, k, { [board.member.name]: to.number }, versionOf(object))
        await invalidateAfterWrite(queryClient, entity.id, k)
      }
      // The cached object (version, $actions, $canWrite) describes the card before the move: the next move must load it again.
      await queryClient.invalidateQueries({ queryKey: keelKeys.object(entity.id, k), exact: true })
      notifications.show({ color: 'green', message: t('kanban.moved', { column: to.caption }), autoClose: 2000 })
    } catch (error) {
      fail(error)
    } finally {
      settle(k)
    }
  }

  /** Drops `row` on column `to` (drag & drop or the "Move to" menu). */
  const move = (row: Row, to: KanbanColumn) => {
    const k = keyOf(row)
    if (!k || pending.has(k)) return
    const object = objectOf(row)
    if (!canMove(entity, board, row, to, object)) return refuse(to)
    const from = columnOf(board, row)
    const action = board.mode.kind === 'transition' ? transitionFor(entity, board, from?.name ?? '', to.name, object) ?? null : null
    setPending((prev) => new Map(prev).set(k, { to: to.name, row }))
    if (action?.transition?.requireReason || action?.confirmation) return setDialog({ key: k, row, to, action })
    void execute(k, row, to, action)
  }

  /** Confirms the dialog (with the reason) or cancels it (the card goes back). */
  const confirm = (reason: string | null) => {
    const d = dialog
    setDialog(null)
    if (!d) return
    if (reason === null) return settle(d.key)
    void execute(d.key, d.row, d.to, d.action, reason)
  }

  return { pending, objectOf, dialog, move, confirm, load, keyOf }
}
