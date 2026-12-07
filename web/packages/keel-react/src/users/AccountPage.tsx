import { Alert, Badge, Group, Loader, Paper, Stack, Table, Text, Title } from '@mantine/core'
import { IconUserCircle } from '@tabler/icons-react'
import type { MeRole } from '../api/usersTypes'
import { t } from '../i18n/i18n'
import { ViewProblem } from '../views/common/ProblemAlert'
import { useMe } from './hooks'

const sourceColor: Record<MeRole['source'], string> = { token: 'blue', database: 'teal', both: 'grape' }

/** "My account" (route `/_keel/account`, `/api/me`): identity, role source and every role with where it comes from. */
export function AccountPage() {
  const me = useMe()
  if (me.isPending) return <Loader size="sm" m="xl" aria-label={t('common.loading')} />
  if (me.isError) return <ViewProblem error={me.error} />
  const data = me.data
  return (
    <Stack gap="md" data-testid="keel-account-page" maw={800}>
      <Group gap="xs">
        <IconUserCircle size={22} aria-hidden />
        <Title order={3}>{t('account.title')}</Title>
      </Group>
      <Text fz="sm">{t('account.intro')}</Text>
      {data.viewAs ? <Alert color="yellow">{t('account.viewAs')}</Alert> : null}
      <Paper withBorder p="sm">
        <Table variant="vertical" withRowBorders={false}>
          <Table.Tbody>
            <Table.Tr><Table.Th w={180}>{t('account.name')}</Table.Th><Table.Td data-testid="keel-account-name">{data.name}</Table.Td></Table.Tr>
            {data.email ? <Table.Tr><Table.Th>{t('account.email')}</Table.Th><Table.Td>{data.email}</Table.Td></Table.Tr> : null}
            <Table.Tr><Table.Th>{t('account.userId')}</Table.Th><Table.Td ff="monospace" fz="xs">{data.id}</Table.Td></Table.Tr>
            <Table.Tr><Table.Th>{t('account.tenant')}</Table.Th><Table.Td ff="monospace" fz="xs">{data.tenantId}</Table.Td></Table.Tr>
            <Table.Tr>
              <Table.Th>{t('account.roleSource')}</Table.Th>
              <Table.Td data-testid="keel-account-role-source" data-mode={data.roleSource}>{t(`account.roleSource.${data.roleSource}`)}</Table.Td>
            </Table.Tr>
          </Table.Tbody>
        </Table>
      </Paper>
      <Title order={4}>{t('account.roles')}</Title>
      {data.roles.length === 0 ? <Text c="dimmed" fz="sm">{t('account.noRoles')}</Text> : null}
      <Stack gap={6}>
        {data.roles.map((role) => (
          <Group key={role.name} gap="xs" data-testid="keel-account-role" data-role={role.name} data-source={role.source}>
            <Text fw={500} fz="sm">{role.name}</Text>
            <Badge size="sm" variant="light" color={sourceColor[role.source]} tt="none">{t(`account.source.${role.source}`)}</Badge>
            {role.administrative ? <Badge size="sm" variant="light" color="grape" tt="none">{t('users.adminRole')}</Badge> : null}
            {role.known ? null : <Badge size="sm" variant="outline" color="gray" tt="none">{t('account.unknownRole')}</Badge>}
          </Group>
        ))}
      </Stack>
      {data.operator ? <Alert color="blue" data-testid="keel-account-operator">{t('account.operator')}</Alert> : null}
    </Stack>
  )
}
