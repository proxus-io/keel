import { Alert, Button, Group, Modal, Stack, Text, TextInput } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconAlertTriangle } from '@tabler/icons-react'
import { useState } from 'react'
import { errorMessage } from '../../api/client'
import { useKeel } from '../../context'
import { formatDateTime } from '../../format'
import { t } from '../../i18n/i18n'
import { dashboardsApi } from '../api/dashboardsApi'
import type { Builder } from './useBuilder'

/** "Save with message…": the message is stored with the version (versions drawer). */
export function SaveMessageDialog({ opened, builder, onClose }: { opened: boolean; builder: Builder; onClose: () => void }) {
  const [message, setMessage] = useState('')
  const submit = async () => {
    if (await builder.save(message.trim() || undefined)) {
      setMessage('')
      onClose()
    }
  }
  return (
    <Modal opened={opened} onClose={onClose} title={t('dashbuild.saveWithMessage')} data-testid="keel-dashbuild-save-dialog">
      <form onSubmit={(e) => { e.preventDefault(); void submit() }}>
        <Stack gap="sm">
          <TextInput label={t('dashbuild.versionMessage')} placeholder={t('dashbuild.versionMessageHint')} value={message} maxLength={500}
            onChange={(e) => setMessage(e.currentTarget.value)} data-autofocus data-testid="keel-dashbuild-save-message-input" />
          <Group justify="flex-end" gap="xs">
            <Button variant="default" size="xs" onClick={onClose}>{t('common.cancel')}</Button>
            <Button type="submit" size="xs" loading={builder.saving}>{t('common.save')}</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}

/** 409 on save: someone else saved in between. Reload theirs (dropping these edits) or keep these edits as a personal copy. */
export function ConflictDialog({ builder }: { builder: Builder }) {
  const { client } = useKeel()
  const [loading, setLoading] = useState(false)
  const reload = async () => {
    if (!builder.id) return
    setLoading(true)
    try {
      builder.resetTo(await dashboardsApi(client).get(builder.id))
    } catch (error) {
      notifications.show({ color: 'red', message: errorMessage(error) })
    } finally {
      setLoading(false)
    }
  }
  return (
    <Modal opened={builder.conflict} onClose={builder.closeConflict} title={t('dashbuild.conflict.title')} data-testid="keel-dashbuild-conflict">
      <Stack gap="md">
        <Alert color="orange" variant="light" icon={<IconAlertTriangle size={18} />}>{t('dashbuild.conflict.message')}</Alert>
        <Group justify="flex-end" gap="xs">
          <Button variant="default" size="xs" onClick={builder.closeConflict}>{t('common.cancel')}</Button>
          <Button variant="light" color="red" size="xs" loading={loading} onClick={() => void reload()} data-testid="keel-dashbuild-conflict-reload">
            {t('dashbuild.conflict.reload')}
          </Button>
          <Button size="xs" loading={builder.saving} onClick={() => void builder.saveAsCopy()} data-testid="keel-dashbuild-conflict-copy">
            {t('dashbuild.conflict.copy')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}

/** Asks before throwing away unsaved edits. */
export function DiscardDialog({ opened, onClose, onConfirm }: { opened: boolean; onClose: () => void; onConfirm: () => void }) {
  return (
    <Modal opened={opened} onClose={onClose} title={t('dashbuild.discardTitle')} centered data-testid="keel-dashbuild-discard-dialog">
      <Stack gap="md">
        <Text fz="sm">{t('dashbuild.discardMessage')}</Text>
        <Group justify="flex-end" gap="xs">
          <Button variant="default" size="xs" onClick={onClose}>{t('dashbuild.keepEditing')}</Button>
          <Button color="red" variant="light" size="xs" onClick={() => { onConfirm(); onClose() }} data-testid="keel-dashbuild-discard-confirm">
            {t('dashbuild.discard')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}

/** Banner offering an autosaved local draft (newer than the stored dashboard). */
export function DraftBanner({ builder }: { builder: Builder }) {
  const draft = builder.pendingDraft
  if (!draft) return null
  const stale = draft.baseVersion !== null && builder.version !== null && draft.baseVersion !== builder.version
  return (
    <Alert color="blue" variant="light" m="md" mb={0} title={t('dashbuild.draft.title')} data-testid="keel-dashbuild-draft">
      <Stack gap="xs">
        <Text fz="sm">
          {t('dashbuild.draft.message', { time: formatDateTime(draft.savedAt) })}
          {stale ? ` ${t('dashbuild.draft.stale')}` : ''}
        </Text>
        <Group gap="xs">
          <Button size="xs" onClick={builder.restoreDraft} data-testid="keel-dashbuild-draft-restore">{t('dashbuild.draft.restore')}</Button>
          <Button size="xs" variant="default" onClick={builder.dropDraft}>{t('dashbuild.draft.drop')}</Button>
        </Group>
      </Stack>
    </Alert>
  )
}
