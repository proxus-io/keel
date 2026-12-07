import { Button, Group, Modal, Stack, Text, TextInput } from '@mantine/core'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { ProblemAlert } from '../views/common/ProblemAlert'

export interface ViewAsDialogProps {
  opened: boolean
  onClose: () => void
  /** Known roles to view as. */
  roles: string[]
  userId?: string
  /** Where to go once the session starts (default: the start page), e.g. the explained entity's list. */
  landing?: string
}

/** Asks for the audit reason and starts a read-only view-as session; the app then reloads as those roles at `landing`. */
export function ViewAsDialog({ opened, onClose, roles, userId, landing }: ViewAsDialogProps) {
  const { startViewAs } = useKeel()
  const navigate = useNavigate()
  const [reason, setReason] = useState('')
  const [userName, setUserName] = useState('')
  const [error, setError] = useState<unknown>(null)
  const [pending, setPending] = useState(false)
  const trimmed = reason.trim()
  const start = async () => {
    setPending(true)
    setError(null)
    try {
      await startViewAs({ roles, reason: trimmed, ...(userId ? { userId } : {}), ...(userName.trim() ? { userName: userName.trim() } : {}) })
      onClose()
      void navigate({ to: landing ?? '/' })
    } catch (e) {
      setError(e)
    } finally {
      setPending(false)
    }
  }
  return (
    <Modal opened={opened} onClose={onClose} title={t('security.viewAsTitle', { roles: roles.join(', ') })} centered>
      <Stack gap="sm">
        <Text fz="sm" c="dimmed">
          {t('security.viewAsHint')}
        </Text>
        <TextInput
          label={t('security.reason')}
          required
          maxLength={500}
          value={reason}
          onChange={(e) => setReason(e.currentTarget.value)}
          data-testid="keel-view-as-reason"
          data-autofocus
        />
        <TextInput label={t('security.userName')} maxLength={200} value={userName} onChange={(e) => setUserName(e.currentTarget.value)} />
        {error ? <ProblemAlert error={error} /> : null}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" size="xs" onClick={onClose}>
            {t('common.cancel')}
          </Button>
          <Button color="orange" size="xs" loading={pending} disabled={trimmed.length === 0} onClick={() => void start()} data-testid="keel-view-as-start">
            {t('security.startViewAs')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}
