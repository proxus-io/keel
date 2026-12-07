import { zodResolver } from '@hookform/resolvers/zod'
import { Alert, Button, Grid, Group, Menu, Modal, Stack, Text } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import {
  IconArrowBackUp,
  IconBan,
  IconBolt,
  IconCheck,
  IconChevronDown,
  IconFlag,
  IconLink,
  IconLock,
  IconPercentage,
  IconPlayerPlay,
  IconTrash,
  type Icon,
} from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import { useMemo, useState } from 'react'
import { useForm, type Resolver } from 'react-hook-form'
import {
  actionEnabled,
  actionErrorMessage,
  actionIds,
  groupActions,
  parameterDefaults,
  parametersBody,
  parametersEntity,
  serverActions,
  splitErrors,
} from '../../actions/actions'
import { useRunAction, versionOf } from '../../api/hooks'
import type { ActionMeta, ActionResult, EntityMeta, Row } from '../../api/types'
import type { FormValues } from '../../schema/formValues'
import { entityFormSchema } from '../../schema/metaZod'
import { paths } from '../../shell/paths'
import { MemberField } from '../detail/MemberField'
import { t } from '../../i18n/i18n'
import { showCancelled, useControllerScope, useControllerSnapshot } from '../../controllers/ControllerScope'

/** Tabler icons for ActionAttribute.Icon names (a fixed map keeps the bundle small); unknown names get a generic icon. */
const icons: Record<string, Icon> = {
  'player-play': IconPlayerPlay,
  ban: IconBan,
  percentage: IconPercentage,
  flag: IconFlag,
  check: IconCheck,
  trash: IconTrash,
  lock: IconLock,
  'arrow-back-up': IconArrowBackUp,
  link: IconLink,
}
export const ActionIcon = ({ name }: { name?: string }) => {
  const I = (name && icons[name]) || IconBolt
  return <I size={14} aria-hidden />
}

export interface ServerActionsProps {
  entity: EntityMeta
  /** Selected rows (list) or the loaded object (detail). */
  targets: readonly Row[]
  context: 'list' | 'edit'
  /** Called after a successful run (e.g. to clear the grid selection). */
  onDone?: (result: ActionResult) => void
  /** Called with a failure first; return true when it was handled (e.g. a concurrency conflict shown by the view). */
  onError?: (error: unknown) => boolean
}

type Pending = { action: ActionMeta; value?: string }

/**
 * The server actions of an entity (meta.actions, already trimmed to what the caller may run): simple actions as buttons,
 * categories as menus, single-choice actions as a menu of choices, popup actions with a generated parameters form.
 * Confirmation texts open a modal first. Results show as notifications; failures (400 with `errors` / `invalidIds`, 403, 404)
 * as notifications or — for parameter errors — on the popup's fields.
 */
export function ServerActions({ entity, targets, context, onDone, onError }: ServerActionsProps) {
  const navigate = useNavigate()
  const run = useRunAction(entity.id)
  const [confirming, setConfirming] = useState<Pending | null>(null)
  const [popup, setPopup] = useState<ActionMeta | null>(null)
  const all = useMemo(() => serverActions(entity), [entity])
  // View controllers may hide or disable actions (UI only; the server still checks permissions and target criteria).
  const scope = useControllerScope()
  const states = useControllerSnapshot(scope).actions
  const actions = all.filter((a) => !states[a.id]?.hidden)
  if (actions.length === 0 || !entity.key) return null
  const { buttons, menus } = groupActions(actions)

  const execute = async (action: ActionMeta, parameters?: Row): Promise<unknown> => {
    const info = { id: action.id, caption: action.caption, source: 'server' as const }
    if (scope) {
      const outcome = await scope.actionExecuting(info, targets, parameters)
      if (!outcome.ok) {
        showCancelled(outcome, action.caption)
        return null
      }
    }
    try {
      const ids = actionIds(entity, action, targets)
      // A single target is protected by its loaded version (If-Match): a stale object fails with a concurrency conflict.
      const version = ids.length === 1 && targets.length === 1 ? versionOf(targets[0]) : null
      const result = await run.mutateAsync({ actionId: action.id, request: { ids, parameters }, version })
      notifications.show({ color: 'green', title: action.caption, message: result.message ?? t('actions.completed', { action: action.caption }) })
      onDone?.(result)
      scope?.actionExecuted({ action: info, targets, result })
      if (result.navigateTo) await navigate({ to: paths.detail(result.navigateTo.entityId, result.navigateTo.id) })
      return null
    } catch (error) {
      scope?.actionExecuted({ action: info, targets, error })
      return error
    }
  }

  const fail = (action: ActionMeta, error: unknown) => {
    if (onError?.(error)) return
    notifications.show({ color: 'red', title: t('actions.failed', { action: action.caption }), message: actionErrorMessage(error) })
  }

  const start = (action: ActionMeta, value?: string) => {
    if (action.kind === 'popup') return setPopup(action)
    if (action.confirmation) return setConfirming({ action, value })
    void execute(action, value === undefined ? undefined : { value }).then((error) => error && fail(action, error))
  }

  const disabledReason = (a: ActionMeta) =>
    actionEnabled(a, targets)
      ? undefined
      : a.selection === 'single' && targets.length !== 1
        ? t('actions.selectOne')
        : targets.length === 0
          ? t('actions.selectAny')
          : t('actions.notAvailable')
  const reasonOf = (a: ActionMeta) => {
    const state = states[a.id]
    return disabledReason(a) ?? (state?.disabled ? (state.reason ?? t('actions.notAvailable')) : undefined)
  }

  const button = (a: ActionMeta) => {
    const reason = reasonOf(a)
    if (a.kind === 'singleChoice') {
      return (
        <Menu key={a.id} position="bottom-start" shadow="md">
          <Menu.Target>
            <Button size="xs" variant="default" disabled={!!reason} title={reason} leftSection={<ActionIcon name={a.icon} />}
              rightSection={<IconChevronDown size={12} />} data-testid={`keel-action-${a.name}`}>
              {a.caption}
            </Button>
          </Menu.Target>
          <Menu.Dropdown>
            {(a.choices ?? []).map((c) => (
              <Menu.Item key={c.value} onClick={() => start(a, c.value)} data-testid={`keel-choice-${a.name}-${c.value}`}>
                {c.caption}
              </Menu.Item>
            ))}
          </Menu.Dropdown>
        </Menu>
      )
    }
    return (
      <Button key={a.id} size="xs" variant="default" disabled={!!reason} title={reason} leftSection={<ActionIcon name={a.icon} />}
        loading={run.isPending && run.variables?.actionId === a.id} onClick={() => start(a)} data-testid={`keel-action-${a.name}`}>
        {a.caption}
        {a.kind === 'popup' ? '…' : ''}
      </Button>
    )
  }

  return (
    <Group gap="xs" wrap="wrap" data-testid="keel-server-actions" data-context={context}>
      {context === 'list' && targets.length > 0 ? (
        <Text fz="xs" c="dimmed" data-testid="keel-selection-count">
          {t('common.selectedCount', { count: targets.length })}
        </Text>
      ) : null}
      {buttons.map(button)}
      {menus.map(([category, items]) => (
        <Menu key={category} position="bottom-start" shadow="md">
          <Menu.Target>
            <Button size="xs" variant="default" rightSection={<IconChevronDown size={12} />} data-testid={`keel-action-menu-${category}`}>
              {items[0]?.categoryCaption ?? category}
            </Button>
          </Menu.Target>
          <Menu.Dropdown>
            {items.map((a) => (
              <Menu.Item key={a.id} leftSection={<ActionIcon name={a.icon} />} disabled={!!reasonOf(a)} title={reasonOf(a)} onClick={() => start(a)}
                data-testid={`keel-action-${a.name}`}>
                {a.caption}
                {a.kind === 'popup' ? '…' : ''}
              </Menu.Item>
            ))}
          </Menu.Dropdown>
        </Menu>
      ))}
      <Modal opened={!!confirming} onClose={() => setConfirming(null)} title={confirming?.action.caption} centered>
        <Stack gap="md">
          <Text fz="sm">{confirming?.action.confirmation}</Text>
          {targets.length > 1 && confirming?.action.selection !== 'none' ? (
            <Text fz="xs" c="dimmed">{t('common.objectsSelected', { count: targets.length })}</Text>
          ) : null}
          <Group justify="flex-end" gap="xs">
            <Button variant="default" size="xs" onClick={() => setConfirming(null)}>
              {t('common.cancel')}
            </Button>
            <Button size="xs" loading={run.isPending} data-autofocus data-testid="keel-action-confirm"
              onClick={() => {
                const pending = confirming!
                void execute(pending.action, pending.value === undefined ? undefined : { value: pending.value }).then((error) => {
                  setConfirming(null)
                  if (error) fail(pending.action, error)
                })
              }}>
              {confirming?.action.caption}
            </Button>
          </Group>
        </Stack>
      </Modal>
      {popup ? (
        <ParametersModal
          action={popup}
          count={targets.length}
          running={run.isPending}
          onClose={() => setPopup(null)}
          onRun={async (parameters) => {
            const error = await execute(popup, parameters)
            if (!error) setPopup(null)
            return error
          }}
          onFail={(error) => {
            setPopup(null)
            fail(popup, error)
          }}
        />
      ) : null}
    </Group>
  )
}

interface ParametersModalProps {
  action: ActionMeta
  count: number
  running: boolean
  onClose: () => void
  /** Runs the action; resolves with the error, or null on success. */
  onRun: (parameters: Row) => Promise<unknown>
  /** A failure that is not about the parameters (403, 404, invalidIds): the modal closes. */
  onFail: (error: unknown) => void
}

/** Popup form of a [ParametersObject]: editors and zod rules from its metadata, server errors (400 errors) on the fields. */
function ParametersModal({ action, count, running, onClose, onRun, onFail }: ParametersModalProps) {
  const entity = useMemo(() => parametersEntity(action)!, [action])
  const schema = useMemo(() => entityFormSchema(entity, 'create'), [entity])
  const [general, setGeneral] = useState<string[]>([])
  const form = useForm<FormValues>({
    resolver: zodResolver(schema) as unknown as Resolver<FormValues>,
    defaultValues: parameterDefaults(action),
    mode: 'onTouched',
  })

  const submit = form.handleSubmit(async (values) => {
    setGeneral([])
    const error = await onRun(parametersBody(entity.members, values))
    if (!error) return
    const { fields, general: other } = splitErrors(error, entity.members)
    if (Object.keys(fields).length === 0 && other.length === 0) return onFail(error)
    for (const [name, message] of Object.entries(fields)) form.setError(name, { type: 'server', message })
    setGeneral(other)
  })

  return (
    <Modal opened onClose={onClose} title={entity.caption || action.caption} centered data-testid="keel-action-popup">
      <form
        noValidate
        aria-label={t('actions.parameters', { action: action.caption })}
        onSubmit={(e) => {
          e.preventDefault()
          void submit()
        }}
      >
        <Stack gap="md">
          {action.confirmation ? <Text fz="sm">{action.confirmation}</Text> : null}
          {general.length > 0 ? (
            <Alert color="red" variant="light" role="alert">
              {general.join(' ')}
            </Alert>
          ) : null}
          <Grid gap="sm">
            {entity.members.map((member) => (
              <Grid.Col key={member.id} span={12}>
                <MemberField entity={entity} member={member} control={form.control} readOnly={false} object={null} />
              </Grid.Col>
            ))}
          </Grid>
          <Group justify="space-between" gap="xs">
            <Text fz="xs" c="dimmed">
              {action.selection === 'none' ? '' : count === 1 ? t('common.oneObjectSelected') : t('common.manyObjectsSelected', { count })}
            </Text>
            <Group gap="xs">
              <Button variant="default" size="xs" onClick={onClose}>
                {t('common.cancel')}
              </Button>
              <Button type="submit" size="xs" loading={running} data-testid="keel-action-run">
                {action.caption}
              </Button>
            </Group>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
