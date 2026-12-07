import { Avatar, Badge, Group, Menu, Text, UnstyledButton } from '@mantine/core'
import { IconLogout, IconSettings } from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import { paths, t } from '@keel/react'

export function UserMenu({ name, roles, onSignOut }: { name: string; roles: string[]; onSignOut: () => void }) {
  const navigate = useNavigate()
  return (
    <Menu position="bottom-end" shadow="md">
      <Menu.Target>
        <UnstyledButton data-testid="user-menu" title={t('sample.account')}>
          <Group gap={6} wrap="nowrap">
            <Avatar size="sm" radius="xl" color="indigo" aria-hidden>
              {name.slice(0, 2).toUpperCase()}
            </Avatar>
            <Text fz="sm" fw={500}>
              {name}
            </Text>
          </Group>
        </UnstyledButton>
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Label>{t('sample.roles')}</Menu.Label>
        <Group gap={4} px="sm" pb="xs" maw={240}>
          {roles.map((r) => (
            <Badge key={r} size="sm" variant="light" tt="none">
              {r}
            </Badge>
          ))}
        </Group>
        <Menu.Divider />
        <Menu.Item leftSection={<IconSettings size={14} />} onClick={() => void navigate({ to: paths.settings() })} data-testid="user-menu-settings">
          {t('settings.nav')}
        </Menu.Item>
        <Menu.Item leftSection={<IconLogout size={14} />} onClick={onSignOut}>
          {t('sample.signOut')}
        </Menu.Item>
      </Menu.Dropdown>
    </Menu>
  )
}
