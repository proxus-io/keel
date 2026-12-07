import { Button, Group, Modal, Stack, Text } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { createContext, use, useEffect, useState, useSyncExternalStore, type ReactNode } from 'react'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { ControllerRuntime, type CancelOutcome, type ControllerHost } from './runtime'
import type { ControllerSnapshot, ControllerViewInfo } from './types'

const ScopeContext = createContext<ControllerRuntime | null>(null)

const EMPTY: ControllerSnapshot = { members: {}, actions: {}, clientActions: [], selectionAware: false, confirm: null }
const noopSubscribe = () => () => {}
const emptySnapshot = () => EMPTY

/** The controller runtime of the enclosing view (null outside list / detail views, e.g. in a dashboard). */
export const useControllerScope = (): ControllerRuntime | null => use(ScopeContext)

/** The merged controller state of a runtime; re-renders only when a controller changes something. */
export const useControllerSnapshot = (runtime: ControllerRuntime | null): ControllerSnapshot =>
  useSyncExternalStore(runtime ? runtime.subscribe : noopSubscribe, runtime ? runtime.getSnapshot : emptySnapshot, runtime ? runtime.getSnapshot : emptySnapshot)

/**
 * Creates the controller runtime of a view instance and activates the registry's matching controllers on mount; they deactivate on
 * unmount or when the view identity (kind, entity, view id, mode) changes. Re-renders, hidden tabs and StrictMode's double effects
 * never leave two activations: the runtime deactivates before it activates again. `host` is read lazily by the controllers.
 */
export function useControllerRuntime(
  view: Omit<ControllerViewInfo, 'instanceId'>,
  host: Omit<ControllerHost, 'api' | 'notify'>,
  existing?: ControllerRuntime,
): ControllerRuntime {
  const { registry, client } = useKeel()
  const [created] = useState(() => existing ?? new ControllerRuntime())
  const runtime = existing ?? created
  const identity = `${view.kind}|${view.entity.id}|${view.id}|${view.mode ?? ''}|${view.nested ? 1 : 0}`
  useEffect(() => {
    runtime.setHost({ ...host, api: client, notify: notify })
  })
  useEffect(() => {
    runtime.activate(view, registry.controllersFor(view))
    return () => runtime.deactivate()
    // eslint-disable-next-line react-hooks/exhaustive-deps -- identity is the content of `view`
  }, [runtime, registry, identity])
  return runtime
}

const notify = ({ message, title, color }: { message: string; title?: string; color?: string }) =>
  notifications.show({ message, title, color: color ?? 'blue' })

/** Shows the message of a cancelled save / action (silently cancelled when there is none). */
export const showCancelled = (outcome: CancelOutcome, title: string) => {
  if (!outcome.ok && outcome.message) notifications.show({ color: 'orange', title, message: outcome.message })
}

/** Provides the runtime to the view's action bar, toolbar and fields, and renders the controllers' confirmation dialog. */
export function ControllerScope({ runtime, children }: { runtime: ControllerRuntime; children: ReactNode }) {
  return (
    <ScopeContext value={runtime}>
      {children}
      <ControllerConfirm runtime={runtime} />
    </ScopeContext>
  )
}

function ControllerConfirm({ runtime }: { runtime: ControllerRuntime }) {
  const { confirm } = useControllerSnapshot(runtime)
  return (
    <Modal opened={!!confirm} onClose={() => confirm?.resolve(false)} title={confirm?.title ?? t('controllers.confirmTitle')} centered
      closeButtonProps={{ 'aria-label': t('common.close') }}>
      <Stack gap="md" data-testid="keel-controller-confirm">
        <Text fz="sm">{confirm?.message}</Text>
        <Group justify="flex-end" gap="xs">
          <Button variant="default" size="xs" onClick={() => confirm?.resolve(false)} data-testid="keel-controller-confirm-cancel">
            {confirm?.cancelLabel ?? t('common.cancel')}
          </Button>
          <Button size="xs" onClick={() => confirm?.resolve(true)} data-autofocus data-testid="keel-controller-confirm-ok">
            {confirm?.confirmLabel ?? t('controllers.confirmOk')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}
