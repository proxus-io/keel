import { ActionIcon, Badge, Button, Card, Group, Menu, Modal, Stack, Text, Tooltip } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import {
  IconBuilding, IconCode, IconCopy, IconDots, IconFolder, IconLock, IconPencil, IconShare, IconStar, IconStarFilled, IconTrash, IconUsers,
} from '@tabler/icons-react'
import { Link, useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { errorMessage } from '../../../api/client'
import { useKeel } from '../../../context'
import { formatDateTime } from '../../../format'
import { t } from '../../../i18n/i18n'
import { paths } from '../../../shell/paths'
import { useDashboardMutation } from '../../api/hooks'
import type { DashboardSummary } from '../../model/wire'
import { dashPaths } from '../dashPaths'
import { normalizeFolder } from '../model/listModel'
import { toggleStar } from '../model/prefs'

export const openPath = (d: DashboardSummary) => (d.kind === 'code' ? paths.dashboard(d.id) : dashPaths.view(d.id))

export function SharingBadge({ item }: { item: DashboardSummary }) {
  if (item.kind === 'code') return <Badge size="xs" variant="light" color="gray" radius="sm" tt="none" leftSection={<IconCode size={10} />}>{t('dashbuild.list.code')}</Badge>
  const scope = item.sharing.scope
  const icon = scope === 'personal' ? <IconLock size={10} /> : scope === 'roles' ? <IconUsers size={10} /> : <IconBuilding size={10} />
  const color = scope === 'personal' ? 'teal' : scope === 'roles' ? 'blue' : 'violet'
  const label = scope === 'roles' && item.sharing.roles?.length ? item.sharing.roles.join(', ') : t(`dashbuild.share.${scope}`)
  return <Badge size="xs" variant="light" color={color} radius="sm" tt="none" leftSection={icon} maw={200}>{label}</Badge>
}

/** One dashboard of the list page: open on click; star; edit, duplicate, share, delete or "Editable copy" (code dashboards). */
export function DashboardCard({ item, starred, canCreate, onShare }: { item: DashboardSummary; starred: boolean; canCreate: boolean; onShare: (id: string) => void }) {
  const navigate = useNavigate()
  const { readOnly } = useKeel()
  const mutation = useDashboardMutation()
  const [deleting, setDeleting] = useState(false)
  const runtime = item.kind === 'runtime'
  const canEdit = runtime && item.canEdit && !readOnly
  const copyThen = (m: Parameters<typeof mutation.mutate>[0]) =>
    mutation.mutate(m, {
      onSuccess: (record) => record && void navigate({ to: dashPaths.edit(record.id) }),
      onError: (error) => notifications.show({ color: 'red', message: errorMessage(error) }),
    })
  const remove = () =>
    mutation.mutate({ kind: 'delete', id: item.id, version: item.version ?? 0 }, {
      onSuccess: () => {
        setDeleting(false)
        notifications.show({ color: 'green', message: t('dashbuild.list.deleted', { title: item.title }) })
      },
      onError: (error) => notifications.show({ color: 'red', message: errorMessage(error) }),
    })
  const folder = normalizeFolder(item.folder)
  return (
    <Card withBorder radius="md" padding="sm" data-testid="keel-dashbuild-card" data-id={item.id} data-kind={item.kind}>
      <Stack gap={6} h="100%">
        <Group justify="space-between" wrap="nowrap" align="flex-start" gap={4}>
          <Text component={Link} to={openPath(item)} fw={600} fz="sm" lineClamp={2} style={{ textDecoration: 'none', color: 'inherit', flex: 1 }}>
            {item.title}
          </Text>
          <Group gap={0} wrap="nowrap">
            <Tooltip label={starred ? t('dashbuild.list.unstar') : t('dashbuild.list.star')}>
              <ActionIcon variant="subtle" color={starred ? 'yellow' : 'gray'} onClick={() => toggleStar(item.id)} aria-pressed={starred}
                aria-label={t('dashbuild.list.star')} data-testid="keel-dashbuild-star">
                {starred ? <IconStarFilled size={16} /> : <IconStar size={16} />}
              </ActionIcon>
            </Tooltip>
            <Menu position="bottom-end" withinPortal>
              <Menu.Target>
                <ActionIcon variant="subtle" color="gray" aria-label={t('dashbuild.more')} data-testid="keel-dashbuild-card-menu"><IconDots size={16} /></ActionIcon>
              </Menu.Target>
              <Menu.Dropdown>
                {canEdit ? <Menu.Item leftSection={<IconPencil size={14} />} component={Link} to={dashPaths.edit(item.id)}>{t('dashbuild.list.edit')}</Menu.Item> : null}
                {runtime && canCreate && !readOnly ? (
                  <Menu.Item leftSection={<IconCopy size={14} />} onClick={() => copyThen({ kind: 'duplicate', id: item.id })} data-testid="keel-dashbuild-duplicate-dashboard">
                    {t('dashbuild.list.duplicate')}
                  </Menu.Item>
                ) : null}
                {!runtime && canCreate && !readOnly ? (
                  <Menu.Item leftSection={<IconCopy size={14} />} onClick={() => copyThen({ kind: 'fromCode', codeId: item.id })} data-testid="keel-dashbuild-from-code">
                    {t('dashbuild.list.editableCopy')}
                  </Menu.Item>
                ) : null}
                {canEdit ? <Menu.Item leftSection={<IconShare size={14} />} onClick={() => onShare(item.id)}>{t('dashbuild.share')}</Menu.Item> : null}
                {canEdit ? (
                  <Menu.Item color="red" leftSection={<IconTrash size={14} />} onClick={() => setDeleting(true)} data-testid="keel-dashbuild-delete">{t('dashbuild.list.delete')}</Menu.Item>
                ) : null}
              </Menu.Dropdown>
            </Menu>
          </Group>
        </Group>
        {folder ? (
          <Group gap={4} wrap="nowrap"><IconFolder size={12} /><Text fz="xs" c="dimmed" truncate>{folder}</Text></Group>
        ) : null}
        <Group gap={4}>
          <SharingBadge item={item} />
          {item.contextEntity ? <Badge size="xs" variant="outline" radius="sm" tt="none">{t('dashbuild.list.context')}</Badge> : null}
          {item.tags.map((tag) => <Badge key={tag} size="xs" variant="default" radius="sm" tt="none">{tag}</Badge>)}
        </Group>
        <Text fz="xs" c="dimmed" mt="auto">
          {[item.ownerName, item.updatedAt ? t('dashbuild.list.updated', { time: formatDateTime(item.updatedAt) }) : ''].filter(Boolean).join(' · ')}
        </Text>
      </Stack>
      <Modal opened={deleting} onClose={() => setDeleting(false)} title={t('dashbuild.list.deleteTitle')} centered>
        <Stack gap="md">
          <Text fz="sm">{t('dashbuild.list.deleteMessage', { title: item.title })}</Text>
          <Group justify="flex-end" gap="xs">
            <Button variant="default" size="xs" onClick={() => setDeleting(false)}>{t('common.cancel')}</Button>
            <Button color="red" size="xs" loading={mutation.isPending} onClick={remove} data-testid="keel-dashbuild-delete-confirm">{t('dashbuild.list.delete')}</Button>
          </Group>
        </Stack>
      </Modal>
    </Card>
  )
}
