import { ActionIcon, Badge, Button, Group, Loader, Modal, Stack, Table, Text, TextInput, Textarea, Title, Tooltip } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconBuilding, IconCheck, IconPencil, IconX } from '@tabler/icons-react'
import { useState } from 'react'
import type { TenantItem } from '../api/usersTypes'
import { formatDateTime } from '../format'
import { t } from '../i18n/i18n'
import { ProblemAlert, ViewProblem } from '../views/common/ProblemAlert'
import { useTenantMutation, useTenants } from './hooks'
import { tenantPatch } from './users'

const tenantName = (tenant: Pick<TenantItem, 'displayName'>) => tenant.displayName || t('tenants.unnamed')

/** Operator view of every tenant (route `/_keel/tenants`, operator role only): rename, suspend and resume. */
export function TenantsPage() {
  const tenants = useTenants()
  const mutation = useTenantMutation()
  const [editing, setEditing] = useState<{ id: string; name: string } | null>(null)
  const [confirm, setConfirm] = useState<TenantItem | null>(null)
  const [reason, setReason] = useState('')
  if (tenants.isPending) return <Loader size="sm" m="xl" aria-label={t('common.loading')} />
  if (tenants.isError) return <ViewProblem error={tenants.error} />

  const rename = (tenant: TenantItem, name: string) => {
    const patch = tenantPatch(tenant, { displayName: name })
    if (!patch) {
      setEditing(null)
      return
    }
    mutation.mutate(
      { id: tenant.id, patch },
      { onSuccess: () => (setEditing(null), notifications.show({ color: 'green', message: t('tenants.renamed') })) },
    )
  }
  const target = confirm
  const toggle = () => {
    if (!target) return
    const patch = tenantPatch(target, { suspended: !target.suspended })
    if (!patch) return
    const suspending = !target.suspended
    mutation.mutate(
      { id: target.id, patch, reason },
      {
        onSuccess: () => {
          setConfirm(null)
          setReason('')
          notifications.show({ color: 'green', message: suspending ? t('tenants.suspendedDone') : t('tenants.resumedDone') })
        },
      },
    )
  }

  return (
    <Stack gap="md" data-testid="keel-tenants-page" maw={1100}>
      <Group gap="xs">
        <IconBuilding size={22} aria-hidden />
        <Title order={3}>{t('tenants.title')}</Title>
      </Group>
      <Text fz="sm">{t('tenants.intro')}</Text>
      {mutation.error && !confirm ? <ProblemAlert error={mutation.error} /> : null}
      <Table striped data-testid="keel-tenants-table">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>{t('tenants.col.name')}</Table.Th>
            <Table.Th>{t('tenants.col.created')}</Table.Th>
            <Table.Th>{t('tenants.col.users')}</Table.Th>
            <Table.Th>{t('tenants.col.active')}</Table.Th>
            <Table.Th>{t('tenants.col.status')}</Table.Th>
            <Table.Th />
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {tenants.data.items.map((tenant) => (
            <Table.Tr key={tenant.id} data-testid="keel-tenants-row" data-tenant-id={tenant.id}>
              <Table.Td>
                {editing?.id === tenant.id ? (
                  <Group gap={4} wrap="nowrap">
                    <TextInput size="xs" aria-label={t('tenants.displayName')} value={editing.name} maxLength={200}
                      onChange={(e) => setEditing({ id: tenant.id, name: e.currentTarget.value })} data-testid="keel-tenant-name-input" />
                    <ActionIcon variant="subtle" aria-label={t('common.save')} onClick={() => rename(tenant, editing.name)} loading={mutation.isPending}>
                      <IconCheck size={14} />
                    </ActionIcon>
                    <ActionIcon variant="subtle" aria-label={t('common.cancel')} onClick={() => setEditing(null)}><IconX size={14} /></ActionIcon>
                  </Group>
                ) : (
                  <Group gap={4} wrap="nowrap">
                    <Text fz="sm">{tenantName(tenant)}</Text>
                    <Tooltip label={t('tenants.rename')}>
                      <ActionIcon variant="subtle" size="sm" aria-label={t('tenants.rename')}
                        onClick={() => setEditing({ id: tenant.id, name: tenant.displayName ?? '' })} data-testid="keel-tenant-rename">
                        <IconPencil size={14} />
                      </ActionIcon>
                    </Tooltip>
                  </Group>
                )}
                <Text fz="xs" c="dimmed" ff="monospace">{tenant.id}</Text>
              </Table.Td>
              <Table.Td><Text fz="sm" component="time" dateTime={tenant.createdAt}>{formatDateTime(tenant.createdAt)}</Text></Table.Td>
              <Table.Td>{tenant.userCount}</Table.Td>
              <Table.Td>{tenant.activeUserCount}</Table.Td>
              <Table.Td>
                <Badge size="sm" variant="light" color={tenant.suspended ? 'red' : 'green'} data-testid="keel-tenant-status">
                  {tenant.suspended ? t('tenants.suspended') : t('tenants.active')}
                </Badge>
              </Table.Td>
              <Table.Td>
                <Button size="xs" variant="light" color={tenant.suspended ? 'green' : 'red'} onClick={() => setConfirm(tenant)} data-testid="keel-tenant-toggle">
                  {tenant.suspended ? t('tenants.resume') : t('tenants.suspend')}
                </Button>
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
      {tenants.data.items.length === 0 ? <Text c="dimmed" fz="sm">{t('tenants.empty')}</Text> : null}
      <Modal opened={target !== null} onClose={() => setConfirm(null)} data-testid="keel-tenant-confirm"
        title={target ? t(target.suspended ? 'tenants.resumeTitle' : 'tenants.suspendTitle', { name: tenantName(target) }) : ''}>
        <Stack gap="sm">
          <Text fz="sm">{target?.suspended ? t('tenants.resumeBody') : t('tenants.suspendBody')}</Text>
          <Textarea label={t('users.reason')} value={reason} onChange={(e) => setReason(e.currentTarget.value)} maxLength={500} autosize minRows={1} />
          {mutation.error ? <ProblemAlert error={mutation.error} /> : null}
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setConfirm(null)}>{t('common.cancel')}</Button>
            <Button color={target?.suspended ? 'green' : 'red'} loading={mutation.isPending} onClick={toggle} data-testid="keel-tenant-confirm-button">
              {t('users.confirm')}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  )
}
