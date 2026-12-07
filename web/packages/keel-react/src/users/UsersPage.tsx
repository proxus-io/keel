import { Badge, Button, Group, Loader, SegmentedControl, Stack, Table, Text, TextInput, Title } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { IconSearch, IconUsers } from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import type { UserStatusFilter, UserSummary } from '../api/usersTypes'
import { formatDateTime } from '../format'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { ProblemAlert, ViewProblem } from '../views/common/ProblemAlert'
import { useUsers } from './hooks'

const PAGE = 50

/** Role badges of a user: effective roles, the database-assigned ones filled. */
export function RoleBadges({ user }: { user: Pick<UserSummary, 'effectiveRoles' | 'roles'> }) {
  const assigned = new Set(user.roles)
  return (
    <Group gap={4} wrap="wrap">
      {user.effectiveRoles.map((role) => (
        <Badge key={role} size="sm" radius="sm" tt="none" fw={500} variant={assigned.has(role) ? 'filled' : 'light'}
          title={assigned.has(role) ? t('users.assigned') : t('users.fromToken')} data-assigned={assigned.has(role) ? 'true' : 'false'}>
          {role}
        </Badge>
      ))}
    </Group>
  )
}

/** User administration (route `/_keel/users`): the tenant's directory with search and status filter; rows open the user. */
export function UsersPage() {
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [debounced] = useDebouncedValue(search, 300)
  const [status, setStatus] = useState<UserStatusFilter>('active')
  const [skip, setSkip] = useState(0)
  const users = useUsers({ search: debounced, status, skip, take: PAGE })
  if (users.isPending) return <Loader size="sm" m="xl" aria-label={t('common.loading')} />
  if (users.isError && !users.data) return <ViewProblem error={users.error} />
  const page = users.data
  const items = page?.items ?? []
  const total = page?.total ?? 0
  const open = (id: string) => void navigate({ to: paths.user(id) })
  return (
    <Stack gap="md" data-testid="keel-users-page" maw={1200}>
      <Group gap="xs">
        <IconUsers size={22} aria-hidden />
        <Title order={3}>{t('users.title')}</Title>
      </Group>
      <Text fz="sm">{t('users.intro')}</Text>
      {users.isError ? <ProblemAlert error={users.error} /> : null}
      <Group gap="sm" align="flex-end">
        <TextInput
          leftSection={<IconSearch size={14} />}
          placeholder={t('users.search')}
          aria-label={t('users.search')}
          value={search}
          onChange={(e) => {
            setSearch(e.currentTarget.value)
            setSkip(0)
          }}
          data-testid="keel-users-search"
          style={{ flex: 1, maxWidth: 360 }}
        />
        <SegmentedControl
          aria-label={t('users.status')}
          value={status}
          onChange={(v) => {
            setStatus(v as UserStatusFilter)
            setSkip(0)
          }}
          data={(['active', 'inactive', 'all'] as const).map((s) => ({ value: s, label: t(`users.status.${s}`) }))}
          data-testid="keel-users-status"
        />
      </Group>
      <Table highlightOnHover striped data-testid="keel-users-table">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>{t('users.col.name')}</Table.Th>
            <Table.Th>{t('users.col.email')}</Table.Th>
            <Table.Th>{t('users.col.roles')}</Table.Th>
            <Table.Th>{t('users.col.lastSeen')}</Table.Th>
            <Table.Th>{t('users.col.status')}</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {items.map((user) => (
            <Table.Tr key={user.id} onClick={() => open(user.id)} style={{ cursor: 'pointer' }} data-testid="keel-users-row" data-user-id={user.id}>
              <Table.Td>
                <Button variant="subtle" size="compact-sm" onClick={(e) => (e.stopPropagation(), open(user.id))} px={0}>
                  {user.name || t('users.unnamed')}
                </Button>
                {user.administrative ? <Badge size="xs" ml={6} color="grape" variant="light">{t('users.administrative')}</Badge> : null}
              </Table.Td>
              <Table.Td>{user.email ?? ''}</Table.Td>
              <Table.Td><RoleBadges user={user} /></Table.Td>
              <Table.Td><Text span fz="sm" component="time" dateTime={user.lastSeen}>{formatDateTime(user.lastSeen)}</Text></Table.Td>
              <Table.Td>
                <Badge size="sm" variant="light" color={user.active ? 'green' : 'gray'} data-testid="keel-users-status-badge">
                  {user.active ? t('users.status.active') : t('users.status.inactive')}
                </Badge>
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
      {items.length === 0 ? <Text c="dimmed" fz="sm" data-testid="keel-users-empty">{t('users.empty')}</Text> : null}
      <Group justify="space-between">
        <Text fz="sm" c="dimmed">{t('users.total', { count: total })}</Text>
        <Group gap="xs">
          <Button variant="default" size="xs" disabled={skip === 0} onClick={() => setSkip(Math.max(0, skip - PAGE))}>{t('users.previous')}</Button>
          <Button variant="default" size="xs" disabled={skip + PAGE >= total} onClick={() => setSkip(skip + PAGE)}>{t('users.next')}</Button>
        </Group>
      </Group>
    </Stack>
  )
}
