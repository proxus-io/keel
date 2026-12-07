import { Alert, Button, Group, Loader, Modal, Radio, Stack, Text } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconLock } from '@tabler/icons-react'
import { useState } from 'react'
import { errorMessage } from '../../api/client'
import { t } from '../../i18n/i18n'
import { ProblemAlert } from '../../views/common/ProblemAlert'
import { isDashboardConflict } from '../api/dashboardsApi'
import { useDashboard, useDashboardMutation } from '../api/hooks'
import type { DashboardScope, DashboardSharing } from '../model/wire'
import { RolesInput } from './pickers'

/** Scope (only me / roles / organization), viewer roles and editor roles. Disabled without the share right. */
export function SharingForm({ value, onChange, canShare }: { value: DashboardSharing; onChange: (next: DashboardSharing) => void; canShare: boolean }) {
  const setScope = (scope: DashboardScope) =>
    onChange(scope === 'personal' ? { scope } : { ...value, scope, ...(scope === 'tenant' ? { roles: undefined } : {}) })
  return (
    <Stack gap="sm">
      {!canShare ? (
        <Alert color="gray" variant="light" icon={<IconLock size={16} />} data-testid="keel-dashbuild-share-denied">{t('dashbuild.share.notAllowed')}</Alert>
      ) : null}
      <Radio.Group value={value.scope} onChange={(v) => setScope(v as DashboardScope)} label={t('dashbuild.share.scope')}>
        <Stack gap={6} mt={4}>
          <Radio value="personal" label={t('dashbuild.share.personal')} description={t('dashbuild.share.personalHint')} disabled={!canShare} />
          <Radio value="roles" label={t('dashbuild.share.roles')} description={t('dashbuild.share.rolesHint')} disabled={!canShare} data-testid="keel-dashbuild-share-roles" />
          <Radio value="tenant" label={t('dashbuild.share.tenant')} description={t('dashbuild.share.tenantHint')} disabled={!canShare} />
        </Stack>
      </Radio.Group>
      {value.scope === 'roles' ? (
        <RolesInput label={t('dashbuild.share.viewRoles')} value={value.roles ?? []} onChange={(roles) => onChange({ ...value, roles })} disabled={!canShare}
          testId="keel-dashbuild-share-view-roles" />
      ) : null}
      {value.scope !== 'personal' ? (
        <RolesInput label={t('dashbuild.share.editRoles')} value={value.editors?.roles ?? []} disabled={!canShare}
          onChange={(roles) => onChange({ ...value, editors: roles.length ? { roles } : undefined })} />
      ) : null}
      <Text fz="xs" c="dimmed">{t('dashbuild.share.dataHint')}</Text>
    </Stack>
  )
}

/** Builder: edits the sharing kept with the next save. */
export function ShareDialog({ opened, value, canShare, onApply, onClose }: {
  opened: boolean
  value: DashboardSharing
  canShare: boolean
  onApply: (sharing: DashboardSharing) => void
  onClose: () => void
}) {
  return (
    <Modal opened={opened} onClose={onClose} title={t('dashbuild.share')} data-testid="keel-dashbuild-share-dialog">
      {opened ? <ShareForm initial={value} canShare={canShare} onSubmit={(s) => { onApply(s); onClose() }} onCancel={onClose} submitLabel={t('dashbuild.apply')} /> : null}
    </Modal>
  )
}

function ShareForm({ initial, canShare, onSubmit, onCancel, submitLabel, busy }: {
  initial: DashboardSharing
  canShare: boolean
  onSubmit: (sharing: DashboardSharing) => void
  onCancel: () => void
  submitLabel: string
  busy?: boolean
}) {
  const [draft, setDraft] = useState(initial)
  const incomplete = draft.scope === 'roles' && !(draft.roles?.length)
  return (
    <Stack gap="md">
      <SharingForm value={draft} onChange={setDraft} canShare={canShare} />
      {incomplete ? <Text fz="xs" c="red">{t('dashbuild.share.rolesRequired')}</Text> : null}
      <Group justify="flex-end" gap="xs">
        <Button variant="default" size="xs" onClick={onCancel}>{t('common.cancel')}</Button>
        <Button size="xs" disabled={!canShare || incomplete} loading={busy} onClick={() => onSubmit(draft)} data-testid="keel-dashbuild-share-apply">
          {submitLabel}
        </Button>
      </Group>
    </Stack>
  )
}

/** List page: loads the dashboard and stores the new sharing at once (a new version). */
export function ShareDashboardDialog({ id, canShare, onClose }: { id: string | null; canShare: boolean; onClose: () => void }) {
  const record = useDashboard(id ?? undefined)
  const mutation = useDashboardMutation()
  const save = (sharing: DashboardSharing) => {
    const r = record.data
    if (!r || !id) return
    mutation.mutate(
      { kind: 'update', id, version: r.version ?? 0, body: { doc: r.doc, sharing } },
      {
        onSuccess: () => {
          notifications.show({ color: 'green', message: t('dashbuild.share.saved') })
          onClose()
        },
        onError: (error) =>
          notifications.show({ color: 'red', message: isDashboardConflict(error) ? t('dashbuild.conflict.message') : errorMessage(error) }),
      },
    )
  }
  return (
    <Modal opened={id !== null} onClose={onClose} title={t('dashbuild.share')} data-testid="keel-dashbuild-share-dialog">
      {record.isLoading ? (
        <Group justify="center"><Loader size="sm" aria-label={t('common.loading')} /></Group>
      ) : record.error ? (
        <ProblemAlert error={record.error} />
      ) : record.data ? (
        <ShareForm key={record.data.version} initial={record.data.sharing} canShare={canShare} onSubmit={save} onCancel={onClose}
          submitLabel={t('common.save')} busy={mutation.isPending} />
      ) : null}
    </Modal>
  )
}
