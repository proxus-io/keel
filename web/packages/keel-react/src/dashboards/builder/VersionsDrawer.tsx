import { Alert, Badge, Button, Drawer, Group, Loader, Modal, Paper, ScrollArea, Stack, Text } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useState } from 'react'
import { errorMessage } from '../../api/client'
import { formatDateTime } from '../../format'
import { t } from '../../i18n/i18n'
import { ProblemAlert } from '../../views/common/ProblemAlert'
import { isDashboardConflict } from '../api/dashboardsApi'
import { useDashboardMutation, useDashboardVersion, useDashboardVersions } from '../api/hooks'
import { DashboardCanvas } from '../view/DashboardCanvas'
import type { Builder } from './useBuilder'

/** Stored versions (newest first): preview one read-only, restore one (a new version copying it). */
export function VersionsDrawer({ opened, builder, onClose }: { opened: boolean; builder: Builder; onClose: () => void }) {
  const versions = useDashboardVersions(builder.id ?? undefined, opened)
  const mutation = useDashboardMutation()
  const [preview, setPreview] = useState<number | null>(null)
  const [confirm, setConfirm] = useState<number | null>(null)
  const items = [...(versions.data?.items ?? [])].sort((a, b) => b.version - a.version)
  const restore = async (version: number) => {
    if (!builder.id || builder.version === null) return
    try {
      const record = await mutation.mutateAsync({ kind: 'restore', id: builder.id, version, current: builder.version })
      if (record) builder.resetTo(record)
      notifications.show({ color: 'green', message: t('dashbuild.versions.restored', { version }) })
      setConfirm(null)
      setPreview(null)
      onClose()
    } catch (error) {
      notifications.show({ color: 'red', message: isDashboardConflict(error) ? t('dashbuild.conflict.message') : errorMessage(error) })
    }
  }
  return (
    <>
      <Drawer opened={opened} onClose={onClose} position="right" title={t('dashbuild.versions')} size="md" data-testid="keel-dashbuild-versions-drawer">
        {versions.isLoading ? (
          <Group justify="center" mt="md"><Loader size="sm" aria-label={t('common.loading')} /></Group>
        ) : versions.error ? (
          <ProblemAlert error={versions.error} onRetry={() => void versions.refetch()} />
        ) : items.length === 0 ? (
          <Text c="dimmed" fz="sm">{t('dashbuild.versions.empty')}</Text>
        ) : (
          <Stack gap="xs">
            {items.map((v) => (
              <Paper key={v.version} withBorder p="xs" radius="sm" data-testid="keel-dashbuild-version">
                <Group justify="space-between" wrap="nowrap" align="flex-start">
                  <Stack gap={2} style={{ minWidth: 0 }}>
                    <Group gap={6}>
                      <Text fz="sm" fw={600}>{t('dashbuild.versions.label', { version: v.version })}</Text>
                      {v.version === builder.version ? <Badge size="xs" variant="light">{t('dashbuild.versions.current')}</Badge> : null}
                    </Group>
                    <Text fz="xs" c="dimmed">{formatDateTime(v.updatedAt)}{v.updatedBy ? ` · ${v.updatedBy}` : ''}</Text>
                    {v.message ? <Text fz="xs" lineClamp={2}>{v.message}</Text> : null}
                  </Stack>
                  <Group gap={4} wrap="nowrap">
                    <Button size="compact-xs" variant="subtle" onClick={() => setPreview(v.version)}>{t('dashbuild.versions.preview')}</Button>
                    <Button size="compact-xs" variant="light" disabled={v.version === builder.version} onClick={() => setConfirm(v.version)}
                      data-testid="keel-dashbuild-version-restore">
                      {t('dashbuild.versions.restore')}
                    </Button>
                  </Group>
                </Group>
              </Paper>
            ))}
          </Stack>
        )}
      </Drawer>
      <VersionPreview id={builder.id} version={preview} onClose={() => setPreview(null)} onRestore={() => preview !== null && setConfirm(preview)} />
      <Modal opened={confirm !== null} onClose={() => setConfirm(null)} title={t('dashbuild.versions.restoreTitle', { version: confirm ?? '' })} centered>
        <Stack gap="md">
          <Text fz="sm">{t('dashbuild.versions.restoreMessage')}</Text>
          {builder.dirty ? <Alert color="orange" variant="light">{t('dashbuild.versions.restoreDirty')}</Alert> : null}
          <Group justify="flex-end" gap="xs">
            <Button variant="default" size="xs" onClick={() => setConfirm(null)}>{t('common.cancel')}</Button>
            <Button size="xs" loading={mutation.isPending} onClick={() => confirm !== null && void restore(confirm)} data-testid="keel-dashbuild-version-restore-confirm">
              {t('dashbuild.versions.restore')}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </>
  )
}

function VersionPreview({ id, version, onClose, onRestore }: { id: string | null; version: number | null; onClose: () => void; onRestore: () => void }) {
  const record = useDashboardVersion(id ?? undefined, version)
  return (
    <Modal opened={version !== null} onClose={onClose} title={t('dashbuild.versions.previewTitle', { version: version ?? '' })} size="90%"
      data-testid="keel-dashbuild-version-preview">
      {record.isLoading ? (
        <Group justify="center" mt="md"><Loader size="sm" aria-label={t('common.loading')} /></Group>
      ) : record.error ? (
        <ProblemAlert error={record.error} />
      ) : record.data ? (
        <Stack gap="sm">
          <ScrollArea.Autosize mah="70vh">
            <DashboardCanvas doc={record.data.doc} hiddenElements={record.data.hiddenElements} />
          </ScrollArea.Autosize>
          <Group justify="flex-end">
            <Button size="xs" onClick={onRestore}>{t('dashbuild.versions.restore')}</Button>
          </Group>
        </Stack>
      ) : null}
    </Modal>
  )
}
