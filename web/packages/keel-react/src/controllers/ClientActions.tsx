import { ActionIcon as MantineActionIcon, Button, Menu, Tooltip } from '@mantine/core'
import { IconDots } from '@tabler/icons-react'
import { isValidElement, useState } from 'react'
import type { Row } from '../api/types'
import { t } from '../i18n/i18n'
import { ActionIcon } from '../views/common/ServerActions'
import { showCancelled, useControllerScope, useControllerSnapshot } from './ControllerScope'
import { clientActionReason } from './runtime'
import type { ClientActionDef, ClientActionTarget } from './types'

const iconOf = (icon: ClientActionDef['icon']) =>
  icon === undefined ? null : typeof icon === 'string' ? <ActionIcon name={icon} /> : isValidElement(icon) ? icon : null

/**
 * The client actions controllers added for `target` (buttons; 'menu' renders the "More" menu). Hidden ones (setActionState) are
 * left out, disabled ones show their reason. Running one goes through actionExecuting / actionExecuted.
 */
export function ClientActions({ target, targets }: { target: ClientActionTarget; targets: readonly Row[] }) {
  const runtime = useControllerScope()
  const snapshot = useControllerSnapshot(runtime)
  const [running, setRunning] = useState<string | null>(null)
  const actions = snapshot.clientActions.filter((a) => (a.target ?? 'actionBar') === target && !snapshot.actions[a.id]?.hidden)
  if (!runtime || actions.length === 0) return null

  const run = (action: ClientActionDef) => {
    setRunning(action.id)
    void runtime.runClientAction(action.id, targets).then((outcome) => {
      setRunning(null)
      showCancelled(outcome, action.caption)
    })
  }

  if (target === 'menu') {
    return (
      <Menu position="bottom-end" shadow="md">
        <Menu.Target>
          <Tooltip label={t('controllers.more')}>
            <MantineActionIcon variant="default" size="md" aria-label={t('controllers.more')} data-testid="keel-client-actions-menu">
              <IconDots size={16} />
            </MantineActionIcon>
          </Tooltip>
        </Menu.Target>
        <Menu.Dropdown>
          {actions.map((a) => {
            const reason = clientActionReason(a, targets, snapshot.actions[a.id])
            return (
              <Menu.Item key={a.id} leftSection={iconOf(a.icon)} disabled={!!reason} title={reason} onClick={() => run(a)}
                data-testid={`keel-client-action-${a.id}`}>
                {a.caption}
              </Menu.Item>
            )
          })}
        </Menu.Dropdown>
      </Menu>
    )
  }
  return (
    <>
      {actions.map((a) => {
        const reason = clientActionReason(a, targets, snapshot.actions[a.id])
        return (
          <Button key={a.id} size="xs" variant="default" leftSection={iconOf(a.icon)} disabled={!!reason} title={reason}
            loading={running === a.id} onClick={() => run(a)} data-testid={`keel-client-action-${a.id}`}>
            {a.caption}
          </Button>
        )
      })}
    </>
  )
}
