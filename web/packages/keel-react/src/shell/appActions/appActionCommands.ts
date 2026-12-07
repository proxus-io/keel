import type { ActionMeta, MetaDocument } from '../../api/types'
import { t } from '../../i18n/i18n'
import type { PaletteCommand } from '../palette/paletteCommands'

/** A request to run an app action (from the palette or the header menu); `value` is the chosen value of a single-choice action. */
export interface AppActionRequest {
  action: ActionMeta
  value?: string
}

/** The caller's app actions (meta is already trimmed: deny by default), in declaration order then caption. */
export const appActionsOf = (meta: MetaDocument | undefined): ActionMeta[] =>
  [...(meta?.appActions ?? [])].sort((a, b) => a.order - b.order || a.caption.localeCompare(b.caption))

/** Menu / palette label: popups end with an ellipsis (a form follows). */
export const appActionLabel = (action: ActionMeta): string => (action.kind === 'popup' ? `${action.caption}…` : action.caption)

/**
 * Palette entries of the app actions (`app:<id>`, single-choice actions one entry per choice `app:<id>:<value>`), in the palette's
 * "Actions" group. `start` runs (or opens the confirmation / popup of) the action.
 */
export const appActionCommands = (meta: MetaDocument | undefined, start: (request: AppActionRequest) => void): PaletteCommand[] => {
  const group = t('appActions.group')
  return appActionsOf(meta).flatMap((action): PaletteCommand[] =>
    action.kind === 'singleChoice'
      ? (action.choices ?? []).map((c) => ({
          id: `app:${action.id}:${c.value}`,
          label: `${action.caption}: ${c.caption}`,
          group,
          keywords: [action.id, action.name],
          run: () => start({ action, value: c.value }),
        }))
      : [
          {
            id: `app:${action.id}`,
            label: appActionLabel(action),
            description: action.categoryCaption ?? action.category,
            group,
            keywords: [action.id, action.name],
            run: () => start({ action }),
          },
        ],
  )
}

// ------------------------------------------------------------------ run requests (palette → the shell's app action host)

const listeners = new Set<(request: AppActionRequest) => void>()

/** Asks the mounted {@link AppActionsMenu} to run an app action (confirmation / popup first). No-op when none is mounted. */
export const requestAppAction = (request: AppActionRequest): void => listeners.forEach((l) => l(request))

/** Subscribes the app action host to run requests; returns the unsubscribe function. */
export const subscribeAppActionRequests = (listener: (request: AppActionRequest) => void): (() => void) => {
  listeners.add(listener)
  return () => listeners.delete(listener)
}
