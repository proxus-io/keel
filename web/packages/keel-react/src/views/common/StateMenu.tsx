import { Badge, Button, Group, Menu, Modal, Stack, Text, Textarea } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconChevronDown } from '@tabler/icons-react'
import { useState } from 'react'
import {
  actionErrorMessage,
  MAX_REASON_LENGTH,
  stateOf,
  transitionEnabled,
  transitionRequest,
  transitionsOf,
} from '../../actions/actions'
import { KeelApiError } from '../../api/client'
import { useRunAction, versionOf } from '../../api/hooks'
import type { ActionMeta, ActionResult, EntityMeta, Row, StateMachineMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import { ActionIcon } from './ServerActions'
import { showCancelled, useControllerScope, useControllerSnapshot } from '../../controllers/ControllerScope'

/** The current state of `machine` as a colored badge (state caption from the server, color from the declaration). */
export function StateBadge({ machine, value, size = 'md' }: { machine: StateMachineMeta; value: unknown; size?: 'sm' | 'md' }) {
  const state = stateOf(machine, value)
  if (!state) return null
  return (
    <Badge size={size} variant="light" color={state.color ?? 'gray'} radius="sm" tt="none" fw={600} data-testid="keel-state-badge"
      data-state={state.value}>
      {state.caption}
    </Badge>
  )
}

export interface StateMenuProps {
  entity: EntityMeta
  machine: StateMachineMeta
  /** The loaded object (detail) or the selected rows (list, bulk). */
  targets: readonly Row[]
  context: 'list' | 'edit'
  /** Detail: unsaved changes block transitions (a refetch would overwrite the form). */
  dirty?: boolean
  onDone?: (result: ActionResult) => void
  /** Return true when the error was handled (e.g. a concurrency conflict shown by the view). */
  onError?: (error: unknown) => boolean
}

/**
 * "Change status" menu of a state machine: the transitions the caller may run (meta), enabled when every target is in a source state
 * and — for a loaded object — listed in `$actions` (the server evaluated the guard). Transitions with a confirmation or a required
 * reason open a dialog first; the reason travels in the request body and ends up in the audit log.
 */
export function StateMenu({ entity, machine, targets, context, dirty, onDone, onError }: StateMenuProps) {
  const run = useRunAction(entity.id)
  const [pending, setPending] = useState<ActionMeta | null>(null)
  const [reason, setReason] = useState('')
  const [reasonError, setReasonError] = useState<string | null>(null)
  // View controllers may hide or disable transitions by action id (UI only; the server evaluates guards and permissions).
  const scope = useControllerScope()
  const states = useControllerSnapshot(scope).actions
  const transitions = transitionsOf(entity, machine.id).filter((a) => !states[a.id]?.hidden)
  if (transitions.length === 0 || !entity.key) return null

  const blocked = context === 'edit' && dirty ? t('state.saveFirst') : targets.length === 0 ? t('actions.selectAny') : undefined

  const execute = async (action: ActionMeta, text?: string) => {
    const info = { id: action.id, caption: action.caption, source: 'transition' as const }
    if (scope) {
      const outcome = await scope.actionExecuting(info, targets, text ? { reason: text } : undefined)
      if (!outcome.ok) {
        setPending(null)
        return showCancelled(outcome, action.caption)
      }
    }
    try {
      const request = transitionRequest(entity, targets, text)
      const version = targets.length === 1 ? versionOf(targets[0]) : null
      const result = await run.mutateAsync({ actionId: action.id, request, version })
      const to = machine.states.find((s) => s.value === action.transition?.to)
      notifications.show({ color: 'green', title: action.caption, message: result.message ?? t('state.moved', { state: to?.caption ?? '' }) })
      setPending(null)
      onDone?.(result)
      scope?.actionExecuted({ action: info, targets, result })
    } catch (error) {
      scope?.actionExecuted({ action: info, targets, error })
      const reasonErrors = error instanceof KeelApiError && error.status === 400 ? error.fieldErrors['reason'] : undefined
      if (pending && reasonErrors?.length) return setReasonError(reasonErrors.join(' '))
      setPending(null)
      if (onError?.(error)) return
      notifications.show({ color: 'red', title: t('actions.failed', { action: action.caption }), message: actionErrorMessage(error) })
    }
  }

  const start = (action: ActionMeta) => {
    if (action.transition?.requireReason || action.confirmation) {
      setReason('')
      setReasonError(null)
      setPending(action)
      return
    }
    void execute(action)
  }

  const submit = () => {
    if (!pending) return
    const text = reason.trim()
    if (pending.transition?.requireReason && text.length === 0) return setReasonError(t('state.reasonRequired'))
    if (text.length > MAX_REASON_LENGTH) return setReasonError(t('state.reasonTooLong', { max: MAX_REASON_LENGTH }))
    void execute(pending, text)
  }

  return (
    <>
      <Menu position="bottom-end" shadow="md">
        <Menu.Target>
          <Button size="xs" variant="default" disabled={!!blocked} title={blocked} rightSection={<IconChevronDown size={12} />}
            loading={run.isPending && !pending} data-testid={`keel-state-menu-${machine.name}`}>
            {t('state.change')}
          </Button>
        </Menu.Target>
        <Menu.Dropdown>
          {transitions.map((a) => {
            const state = states[a.id]
            const reason = !transitionEnabled(a, targets, machine)
              ? t('state.notAvailable')
              : state?.disabled
                ? (state.reason ?? t('state.notAvailable'))
                : undefined
            return (
              <Menu.Item key={a.id} leftSection={<ActionIcon name={a.icon} />} disabled={!!reason} title={reason}
                onClick={() => start(a)} data-testid={`keel-transition-${a.name}`}>
                {a.caption}
              </Menu.Item>
            )
          })}
        </Menu.Dropdown>
      </Menu>
      <Modal opened={!!pending} onClose={() => setPending(null)} title={pending?.caption} centered data-testid="keel-transition-dialog"
        closeButtonProps={{ 'aria-label': t('common.close') }}>
        <form
          noValidate
          onSubmit={(e) => {
            e.preventDefault()
            submit()
          }}
        >
          <Stack gap="md">
            {pending?.confirmation ? <Text fz="sm">{pending.confirmation}</Text> : null}
            {targets.length > 1 ? <Text fz="xs" c="dimmed">{t('state.objects', { count: targets.length })}</Text> : null}
            <Textarea
              label={t('state.reason')}
              placeholder={t('state.reasonPlaceholder')}
              required={!!pending?.transition?.requireReason}
              value={reason}
              onChange={(e) => {
                setReason(e.currentTarget.value)
                setReasonError(null)
              }}
              error={reasonError}
              autosize
              minRows={2}
              maxLength={MAX_REASON_LENGTH}
              data-autofocus
              data-testid="keel-transition-reason"
            />
            <Group justify="flex-end" gap="xs">
              <Button variant="default" size="xs" onClick={() => setPending(null)}>
                {t('common.cancel')}
              </Button>
              <Button type="submit" size="xs" loading={run.isPending} data-testid="keel-transition-confirm">
                {pending?.caption}
              </Button>
            </Group>
          </Stack>
        </form>
      </Modal>
    </>
  )
}
