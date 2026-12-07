import { useNavigate } from '@tanstack/react-router'
import { useEffect } from 'react'
import type { EntityMeta, Row } from '../api/types'
import type { ListColumn } from '../model'
import { useControllerRuntime } from './ControllerScope'
import type { ControllerRuntime } from './runtime'
import type { MemberState } from './types'

export interface ListControllersOptions {
  /** The view's runtime (created by the list, which reads its snapshot before the selection exists). */
  runtime: ControllerRuntime
  entity: EntityMeta
  /** Full id of the shown list view. */
  viewId: string
  nested: boolean
  /** The selected rows that are still loaded. */
  selection: readonly Row[]
  rowKey: (row: Row) => string
  refresh: () => void
}

/**
 * Wires a list to its controllers: activation per view instance, selectionChanged when the set of selected keys changes and
 * currentObjectChanged when the single selected row changes (null for none or several). Lists have no focused row and no inline
 * editing: `setValue` is a no-op and member states only hide columns. Tree and board modes have no selection (no events).
 */
export function useListControllers(o: ListControllersOptions): void {
  const navigate = useNavigate()
  const { selection, rowKey } = o
  const single = selection.length === 1 ? selection[0] : undefined
  const runtime = useControllerRuntime(
    { kind: 'list', id: o.viewId, entity: o.entity, nested: o.nested },
    {
      getObject: () => single ?? null,
      getSelection: () => selection,
      getValue: (member) => single?.[member],
      refresh: o.refresh,
      navigate: (path) => void navigate({ to: path }),
    },
    o.runtime,
  )
  const keys = selection.map(rowKey).join('\u0000')
  const currentKey = single ? rowKey(single) : null

  useEffect(() => {
    // the first run reports the initial (empty) selection right after activation
    runtime.selectionChanged(selection)
    // eslint-disable-next-line react-hooks/exhaustive-deps -- keys is the content of `selection`
  }, [runtime, keys, o.viewId])
  useEffect(() => {
    runtime.currentObjectChanged(single ?? null)
    // eslint-disable-next-line react-hooks/exhaustive-deps -- currentKey identifies `single`
  }, [runtime, currentKey, o.viewId])
}

/** Column visibility forced off by controllers (`setMemberState(member, { hidden: true })` hides the member's columns). */
export const controllerHiddenColumns = (
  columns: readonly ListColumn[],
  members: Readonly<Record<string, MemberState>>,
): Record<string, boolean> => {
  const hidden: Record<string, boolean> = {}
  for (const c of columns) if (members[c.member.name]?.hidden) hidden[c.id] = false
  return hidden
}

/** Applies a visibility change of the grid without persisting the controllers' forced values into the user's settings. */
export const withoutForced = (
  previous: Record<string, boolean>,
  next: Record<string, boolean>,
  forced: Record<string, boolean>,
): Record<string, boolean> => {
  const result = { ...next }
  for (const id of Object.keys(forced)) {
    if (id in previous) result[id] = previous[id]!
    else delete result[id]
  }
  return result
}
