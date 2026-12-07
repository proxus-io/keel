import { zodResolver } from '@hookform/resolvers/zod'
import { Alert, Button, Grid, Group, Menu, Modal, Stack, Text } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconBolt, IconChevronDown } from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import { useEffect, useMemo, useRef, useState } from 'react'
import { useForm, type Resolver } from 'react-hook-form'
import { actionErrorMessage, parameterDefaults, parametersBody, parametersEntity, splitErrors } from '../../actions/actions'
import { useMeta, useRunAction } from '../../api/hooks'
import type { ActionMeta, Row } from '../../api/types'
import { t } from '../../i18n/i18n'
import type { FormValues } from '../../schema/formValues'
import { entityFormSchema } from '../../schema/metaZod'
import { MemberField } from '../../views/detail/MemberField'
import { registerPaletteCommands } from '../palette/paletteCommands'
import { paths } from '../paths'
import {
  appActionCommands,
  appActionLabel,
  appActionsOf,
  requestAppAction,
  subscribeAppActionRequests,
  type AppActionRequest,
} from './appActionCommands'

/**
 * The header "Actions" menu of entity-independent app actions (`meta.appActions`, already trimmed to what the caller may run: deny by
 * default). It also contributes them to the command palette and hosts their confirmation and popup forms, so a palette entry and a menu
 * item behave the same. Renders nothing when the caller has no app action. Runs `POST /api/actions/{id}` with no ids.
 */
export function AppActionsMenu() {
  const meta = useMeta()
  const navigate = useNavigate()
  const run = useRunAction('')
  const [confirming, setConfirming] = useState<AppActionRequest | null>(null)
  const [popup, setPopup] = useState<ActionMeta | null>(null)
  const actions = appActionsOf(meta.data)

  useEffect(() => registerPaletteCommands(({ meta: m }) => appActionCommands(m, requestAppAction)), [])

  const execute = async (action: ActionMeta, parameters?: Row): Promise<unknown> => {
    try {
      const result = await run.mutateAsync({ actionId: action.id, request: { ids: [], parameters } })
      notifications.show({ color: 'green', title: action.caption, message: result.message ?? t('actions.completed', { action: action.caption }) })
      if (result.navigateTo) await navigate({ to: paths.detail(result.navigateTo.entityId, result.navigateTo.id) })
      return null
    } catch (error) {
      return error
    }
  }

  const fail = (action: ActionMeta, error: unknown) =>
    notifications.show({ color: 'red', title: t('actions.failed', { action: action.caption }), message: actionErrorMessage(error) })

  const start = ({ action, value }: AppActionRequest) => {
    if (action.kind === 'popup') return setPopup(action)
    if (action.confirmation) return setConfirming({ action, value })
    void execute(action, value === undefined ? undefined : { value }).then((error) => error && fail(action, error))
  }

  // Palette requests arrive outside React's render: they call the latest `start`.
  const startRef = useRef(start)
  useEffect(() => {
    startRef.current = start
  })
  useEffect(() => subscribeAppActionRequests((request) => startRef.current(request)), [])

  const pending = confirming
  return (
    <>
      {actions.length > 0 ? (
        <Menu position="bottom-end" shadow="md" withinPortal>
          <Menu.Target>
            <Button size="xs" variant="default" leftSection={<IconBolt size={14} />} rightSection={<IconChevronDown size={12} />}
              data-testid="keel-app-actions">
              {t('appActions.menu')}
            </Button>
          </Menu.Target>
          <Menu.Dropdown>
            {actions.map((a) =>
              a.kind === 'singleChoice' ? (
                <div key={a.id}>
                  <Menu.Label>{a.caption}</Menu.Label>
                  {(a.choices ?? []).map((c) => (
                    <Menu.Item key={c.value} onClick={() => start({ action: a, value: c.value })} data-testid={`keel-app-action-${a.id}-${c.value}`}>
                      {c.caption}
                    </Menu.Item>
                  ))}
                </div>
              ) : (
                <Menu.Item key={a.id} onClick={() => start({ action: a })} data-testid={`keel-app-action-${a.id}`}>
                  {appActionLabel(a)}
                </Menu.Item>
              ),
            )}
          </Menu.Dropdown>
        </Menu>
      ) : null}
      <Modal opened={!!pending} onClose={() => setConfirming(null)} title={pending?.action.caption} centered data-testid="keel-app-action-confirm-modal">
        <Stack gap="md">
          <Text fz="sm">{pending?.action.confirmation}</Text>
          <Group justify="flex-end" gap="xs">
            <Button variant="default" size="xs" onClick={() => setConfirming(null)}>
              {t('common.cancel')}
            </Button>
            <Button size="xs" loading={run.isPending} data-autofocus data-testid="keel-app-action-confirm"
              onClick={() => {
                if (!pending) return
                const { action, value } = pending
                void execute(action, value === undefined ? undefined : { value }).then((error) => {
                  setConfirming(null)
                  if (error) fail(action, error)
                })
              }}>
              {pending?.action.caption}
            </Button>
          </Group>
        </Stack>
      </Modal>
      {popup ? (
        <AppParametersModal
          action={popup}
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
    </>
  )
}

interface AppParametersModalProps {
  action: ActionMeta
  running: boolean
  onClose: () => void
  /** Runs the action; resolves with the error, or null on success. */
  onRun: (parameters: Row) => Promise<unknown>
  /** A failure that is not about the parameters (403, 404): the modal closes. */
  onFail: (error: unknown) => void
}

/** Popup form of an app action's [ParametersObject]: editors and zod rules from its metadata, server errors (400) on the fields. */
function AppParametersModal({ action, running, onClose, onRun, onFail }: AppParametersModalProps) {
  const entity = useMemo(() => parametersEntity(action), [action])
  const schema = useMemo(() => (entity ? entityFormSchema(entity, 'create') : null), [entity])
  const members = entity?.members ?? []
  const [general, setGeneral] = useState<string[]>([])
  const form = useForm<FormValues>({
    resolver: schema ? (zodResolver(schema) as unknown as Resolver<FormValues>) : undefined,
    defaultValues: parameterDefaults(action),
    mode: 'onTouched',
  })

  const submit = form.handleSubmit(async (values) => {
    setGeneral([])
    const error = await onRun(parametersBody(members, values))
    if (!error) return
    const { fields, general: other } = splitErrors(error, members)
    if (Object.keys(fields).length === 0 && other.length === 0) return onFail(error)
    for (const [name, message] of Object.entries(fields)) form.setError(name, { type: 'server', message })
    setGeneral(other)
  })

  return (
    <Modal opened onClose={onClose} title={entity?.caption || action.caption} centered data-testid="keel-app-action-popup">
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
            {entity
              ? members.map((member) => (
                  <Grid.Col key={member.id} span={12}>
                    <MemberField entity={entity} member={member} control={form.control} readOnly={false} object={null} />
                  </Grid.Col>
                ))
              : null}
          </Grid>
          <Group justify="flex-end" gap="xs">
            <Button variant="default" size="xs" onClick={onClose}>
              {t('common.cancel')}
            </Button>
            <Button type="submit" size="xs" loading={running} data-testid="keel-app-action-run">
              {action.caption}
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
