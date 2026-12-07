import { Button, Group } from '@mantine/core'
import type { ReactNode } from 'react'
import { IconDeviceFloppy, IconPlus, IconRefresh, IconTrash } from '@tabler/icons-react'
import type { ActionResult, EntityMeta, Row } from '../../api/types'
import { canDeleteObject, canWriteObject } from '../../model'
import { ServerActions } from './ServerActions'
import { StateMenu } from './StateMenu'
import { Slot } from './Slot'
import { t } from '../../i18n/i18n'
import { ClientActions } from '../../controllers/ClientActions'
import { useControllerScope, useControllerSnapshot } from '../../controllers/ControllerScope'

/** Ids of the standard actions for `ctx.setActionState` in view controllers. */
export const StandardActionIds = { save: 'keel.save', new: 'keel.new', delete: 'keel.delete', refresh: 'keel.refresh' } as const

export interface ActionBarProps {
  entity: EntityMeta
  /** 'list' shows New/Refresh; 'edit' Save/Delete/New/Refresh; 'create' Save. */
  context: 'list' | 'edit' | 'create'
  object?: Row | null
  onNew?: () => void
  onSave?: () => void
  onDelete?: () => void
  onRefresh?: () => void
  /** Whether the caller can change at least one member (edit) — Save is hidden otherwise. */
  canSave?: boolean
  saving?: boolean
  dirty?: boolean
  /** List: the selected rows (targets of server actions). */
  selection?: readonly Row[]
  /** Called after a server action ran successfully. */
  onActionDone?: (result: ActionResult) => void
  /** Called when a server action failed; return true when the error was handled (no notification). */
  onActionError?: (error: unknown) => boolean
  /** Extra buttons after the standard ones (e.g. Link / Unlink of a many-to-many tab). */
  extra?: ReactNode
}

/**
 * Standard actions, each visible only when meta.operations (and, for an object, its $canWrite / $canDelete) allow it, the
 * entity's server actions (meta.actions: on the selected rows in a list, on the object in a detail view) and the "actionBar"
 * slot for custom client-side actions.
 */
export function ActionBar(p: ActionBarProps) {
  const ops = p.entity.operations
  // View controllers may hide / disable standard actions (restrict only) and add client actions.
  const states = useControllerSnapshot(useControllerScope()).actions
  const showNew = ops.create && p.context !== 'create' && !!p.onNew && !states[StandardActionIds.new]?.hidden
  // In edit mode the loaded object's $canWrite / $canDelete narrow the type-level operations (object criteria).
  const showSave =
    !!p.onSave && (p.context === 'create' ? ops.create : p.context === 'edit' && canWriteObject(p.entity, p.object) && p.canSave !== false) &&
    !states[StandardActionIds.save]?.hidden
  const showDelete = p.context === 'edit' && canDeleteObject(p.entity, p.object) && !!p.onDelete && !states[StandardActionIds.delete]?.hidden
  const showRefresh = !!p.onRefresh && !states[StandardActionIds.refresh]?.hidden
  const targets = p.context === 'list' ? (p.selection ?? []) : p.object ? [p.object] : []
  return (
    <Group gap="xs" wrap="wrap" justify="flex-end" role="toolbar" aria-label={t('actions.toolbar', { entity: p.entity.caption })}>
      <Slot name="actionBar" entity={p.entity} object={p.object ?? null} context={p.context} selection={p.selection} />
      <ClientActions target="actionBar" targets={p.context === 'create' ? [] : targets} />
      {p.context !== 'create' ? (
        <ServerActions
          entity={p.entity}
          context={p.context}
          targets={targets}
          onDone={p.onActionDone}
          onError={p.onActionError}
        />
      ) : null}
      {p.context !== 'create'
        ? (p.entity.stateMachines ?? []).map((machine) => (
            <StateMenu
              key={machine.id}
              entity={p.entity}
              machine={machine}
              context={p.context === 'list' ? 'list' : 'edit'}
              targets={targets}
              dirty={p.dirty}
              onDone={p.onActionDone}
              onError={p.onActionError}
            />
          ))
        : null}
      {showSave ? (
        <Button
          size="xs"
          leftSection={<IconDeviceFloppy size={14} />}
          onClick={p.onSave}
          loading={p.saving}
          disabled={(p.context === 'edit' && p.dirty === false) || !!states[StandardActionIds.save]?.disabled}
          title={states[StandardActionIds.save]?.reason}
        >
          {p.context === 'create' ? t('common.create') : t('common.save')}
        </Button>
      ) : null}
      {showNew ? (
        <Button size="xs" variant={p.context === 'list' ? 'filled' : 'default'} leftSection={<IconPlus size={14} />} onClick={p.onNew}
          disabled={!!states[StandardActionIds.new]?.disabled} title={states[StandardActionIds.new]?.reason}>
          {t('common.new')}
        </Button>
      ) : null}
      {showDelete ? (
        <Button size="xs" variant="default" color="red" leftSection={<IconTrash size={14} />} onClick={p.onDelete}
          disabled={!!states[StandardActionIds.delete]?.disabled} title={states[StandardActionIds.delete]?.reason}>
          {t('common.delete')}
        </Button>
      ) : null}
      {p.extra}
      {showRefresh ? (
        <Button size="xs" variant="default" leftSection={<IconRefresh size={14} />} onClick={p.onRefresh}
          disabled={!!states[StandardActionIds.refresh]?.disabled} title={states[StandardActionIds.refresh]?.reason}>
          {t('common.refresh')}
        </Button>
      ) : null}
      <ClientActions target="menu" targets={p.context === 'create' ? [] : targets} />
    </Group>
  )
}
